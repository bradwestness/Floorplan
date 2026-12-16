using System.Diagnostics;

namespace Floorplan.Verification;

/// <summary>
/// Result status returned by Z3 for a verification condition.
/// </summary>
public enum Z3Status
{
    /// <summary>The negated postcondition is unsatisfiable (contract mathematically proved).</summary>
    Proved,

    /// <summary>A counterexample model was found violating the contract.</summary>
    Counterexample,

    /// <summary>Z3 returned unknown, timed out, or could not be executed.</summary>
    Unknown,
}

/// <summary>
/// Structured outcome of a Z3 verification query.
/// </summary>
/// <param name="Status">Whether the query was proved, refuted, or unknown.</param>
/// <param name="Counterexample">Parsed variable assignments when <see cref="Z3Status.Counterexample"/>.</param>
/// <param name="RawOutput">Raw solver output or diagnostic error message.</param>
/// <param name="FromCache">Whether the verdict was served from the content-addressed proof cache.</param>
public sealed record Z3Verdict(
    Z3Status Status,
    IReadOnlyDictionary<string, string> Counterexample,
    string RawOutput,
    bool FromCache = false);

/// <summary>
/// Invokes the local <c>z3</c> SMT solver over stdin/stdout with SHA-256 content-addressed
/// in-memory and optional on-disk (<c>.floorplan-cache/</c>) proof caching.
/// </summary>
public sealed class Z3Solver
{
    private readonly string _z3Executable;
    private readonly int _timeoutSeconds;
    private readonly ProofCache _cache;

    /// <summary>
    /// Initializes a new instance of the <see cref="Z3Solver"/> class.
    /// </summary>
    /// <param name="z3Executable">Executable name or path for Z3 (defaults to <c>z3</c> on <c>PATH</c>).</param>
    /// <param name="timeoutSeconds">Per-query solver timeout in seconds.</param>
    /// <param name="cacheDirectory">Optional directory for persistent disk proof caching (e.g. <c>.floorplan-cache</c>).</param>
    public Z3Solver(string z3Executable = "z3", int timeoutSeconds = 10, string? cacheDirectory = null)
    {
        _z3Executable = z3Executable;
        _timeoutSeconds = BudgetRules.ClampTimeoutSeconds(timeoutSeconds, 1, 120);
        _cache = new ProofCache(cacheDirectory);
    }

    /// <summary>
    /// Gets the resolved on-disk proof cache directory, or <see langword="null"/> when disk caching is disabled.
    /// </summary>
    public string? CacheDirectory => _cache.CacheDirectory;

    /// <summary>
    /// Executes an SMT-LIB2 query checking whether a negated verification condition is unsatisfiable.
    /// </summary>
    /// <param name="smtScript">Complete SMT-LIB2 script ending with <c>(check-sat)</c> (and optional <c>(get-model)</c>).</param>
    /// <returns>A structured <see cref="Z3Verdict"/>.</returns>
    public Z3Verdict Check(string smtScript)
    {
        ArgumentNullException.ThrowIfNull(smtScript);

        string cacheKey = ProofCache.ComputeKey(smtScript);
        if (_cache.TryGet(cacheKey, out Z3Verdict? cached))
        {
            return cached;
        }

        Z3Verdict verdict = ExecuteZ3(smtScript);
        if (verdict.Status == Z3Status.Proved)
        {
            _cache.StoreProved(cacheKey, verdict);
        }

        return verdict;
    }

    /// <summary>
    /// Parses a Z3 stdout response (<c>unsat</c>, <c>sat</c> + model, or <c>unknown</c>) into a <see cref="Z3Verdict"/>.
    /// </summary>
    /// <param name="stdout">Raw Z3 standard output.</param>
    /// <returns>Parsed <see cref="Z3Verdict"/>.</returns>
    public static Z3Verdict ParseOutput(string stdout)
    {
        ArgumentNullException.ThrowIfNull(stdout);
        string[] lines = stdout.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        string first = lines.FirstOrDefault(static l => !string.IsNullOrWhiteSpace(l))?.Trim() ?? string.Empty;
        Z3Status status = Z3OutputRules.ClassifyStatusLine(first);

        if (status == Z3Status.Counterexample)
        {
            return new Z3Verdict(status, ParseModelAssignments(lines), stdout.Trim());
        }

        return new Z3Verdict(status, new Dictionary<string, string>(StringComparer.Ordinal), stdout.Trim());
    }

    private Z3Verdict ExecuteZ3(string smtScript)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = _z3Executable,
                    Arguments = $"-in -smt2 -T:{_timeoutSeconds}",
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                },
            };

            if (!process.Start())
            {
                return new Z3Verdict(Z3Status.Unknown, new Dictionary<string, string>(StringComparer.Ordinal), "Failed to launch z3 process.");
            }

            StreamWriter standardInput = process.StandardInput;
            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = process.StandardError.ReadToEndAsync();
            Task<bool> stdinTask = Task.Run(() => TryWriteScriptAndCloseStdin(standardInput, smtScript));

            if (!process.WaitForExit((_timeoutSeconds + 5) * 1000))
            {
                _ = TryTerminateProcess(process);
                _ = TryDrainTasks(stdinTask, stdoutTask, stderrTask);
                return new Z3Verdict(Z3Status.Unknown, new Dictionary<string, string>(StringComparer.Ordinal), "z3 timed out.");
            }

            if (!TryCollectOutput(stdinTask, stdoutTask, stderrTask, out string stdout, out string stderr))
            {
                _ = TryTerminateProcess(process);
                _ = TryDrainTasks(stdinTask, stdoutTask, stderrTask);
                return new Z3Verdict(Z3Status.Unknown, new Dictionary<string, string>(StringComparer.Ordinal), "z3 timed out draining output streams.");
            }

            Z3Verdict parsed = ParseOutput(stdout);
            if (parsed.Status == Z3Status.Unknown && !string.IsNullOrWhiteSpace(stderr))
            {
                return parsed with { RawOutput = stderr.Trim() };
            }

            return parsed;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new Z3Verdict(Z3Status.Unknown, new Dictionary<string, string>(StringComparer.Ordinal), $"Unable to execute '{_z3Executable}': {ex.Message}");
        }
    }

    private static bool TryWriteScriptAndCloseStdin(StreamWriter standardInput, string smtScript)
    {
        bool wroteAll = false;
        bool closed = false;
        try
        {
            standardInput.Write(smtScript);
            wroteAll = true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            return false;
        }
        finally
        {
            closed = TryCloseStdin(standardInput);
        }

        return wroteAll && closed;
    }

    private static bool TryCloseStdin(StreamWriter standardInput)
    {
        try
        {
            standardInput.Close();
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            return false;
        }
    }

    private static bool TryCollectOutput(
        Task stdinTask,
        Task<string> stdoutTask,
        Task<string> stderrTask,
        out string stdout,
        out string stderr)
    {
        try
        {
            if (!Task.WaitAll([stdinTask, stdoutTask, stderrTask], millisecondsTimeout: 5000))
            {
                stdout = string.Empty;
                stderr = string.Empty;
                return false;
            }

            stdout = stdoutTask.GetAwaiter().GetResult();
            stderr = stderrTask.GetAwaiter().GetResult();
            return true;
        }
        catch (AggregateException)
        {
            stdout = string.Empty;
            stderr = string.Empty;
            return false;
        }
    }

    private static bool TryTerminateProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            return process.WaitForExit(1000);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private static bool TryDrainTasks(Task stdinTask, Task<string> stdoutTask, Task<string> stderrTask)
    {
        try
        {
            return Task.WaitAll([stdinTask, stdoutTask, stderrTask], millisecondsTimeout: 1000);
        }
        catch (AggregateException)
        {
            return false;
        }
    }

    private static Dictionary<string, string> ParseModelAssignments(string[] lines)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (!line.StartsWith("(define-fun ", StringComparison.Ordinal))
            {
                continue;
            }

            string afterDef = line["(define-fun ".Length..];
            int space = afterDef.IndexOf(' ', StringComparison.Ordinal);
            if (space <= 0)
            {
                continue;
            }

            string name = afterDef[..space];
            if (Z3OutputRules.IsInternalHelperName(name))
            {
                continue;
            }

            string rest = afterDef[(space + 1)..].Trim();
            if (!rest.StartsWith("()", StringComparison.Ordinal))
            {
                continue;
            }

            string? val = ExtractModelValue(lines, i, line);
            if (val is not null)
            {
                values[name] = val;
            }
        }

        return values;
    }

    private static string? ExtractModelValue(string[] lines, int lineIndex, string defineLine)
    {
        if (TryExtractSingleLineBody(defineLine, out string singleBody))
        {
            return NormalizeSmtValue(singleBody);
        }

        if (lineIndex + 1 < lines.Length)
        {
            string next = lines[lineIndex + 1].Trim();
            if (next.EndsWith(')'))
            {
                next = next[..^1].Trim();
            }

            return NormalizeSmtValue(next);
        }

        return null;
    }

    private static bool TryExtractSingleLineBody(string defineLine, out string body)
    {
        body = string.Empty;
        int paramsIdx = defineLine.IndexOf("()", StringComparison.Ordinal);
        if (paramsIdx < 0)
        {
            return false;
        }

        int pos = SkipWhitespace(defineLine, paramsIdx + 2);
        pos = SkipSExpr(defineLine, pos);
        pos = SkipWhitespace(defineLine, pos);

        if (pos >= defineLine.Length || !defineLine.EndsWith(')'))
        {
            return false;
        }

        int bodyEnd = SkipSExpr(defineLine, pos);
        int trailing = SkipWhitespace(defineLine, bodyEnd);
        if (trailing != defineLine.Length - 1 || defineLine[trailing] != ')')
        {
            return false;
        }

        body = defineLine[pos..bodyEnd].Trim();
        return body.Length > 0;
    }

    private static int SkipWhitespace(string text, int index)
    {
        while (index < text.Length && char.IsWhiteSpace(text[index]))
        {
            index++;
        }

        return index;
    }

    private static int SkipSExpr(string text, int index)
    {
        if (index >= text.Length)
        {
            return index;
        }

        if (text[index] == '"')
        {
            index++;
            while (index < text.Length)
            {
                if (text[index] == '"')
                {
                    if (index + 1 < text.Length && text[index + 1] == '"')
                    {
                        index += 2;
                        continue;
                    }

                    return index + 1;
                }

                index++;
            }

            return index;
        }

        if (text[index] == '(')
        {
            int depth = 1;
            index++;
            bool inString = false;
            while (index < text.Length && depth > 0)
            {
                char ch = text[index];
                if (inString)
                {
                    if (ch == '"')
                    {
                        if (index + 1 < text.Length && text[index + 1] == '"')
                        {
                            index += 2;
                            continue;
                        }

                        inString = false;
                    }
                }
                else if (ch == '"')
                {
                    inString = true;
                }
                else if (ch == '(')
                {
                    depth++;
                }
                else if (ch == ')')
                {
                    depth--;
                }

                index++;
            }

            return index;
        }

        while (index < text.Length && !char.IsWhiteSpace(text[index]) && text[index] is not ('(' or ')'))
        {
            index++;
        }

        return index;
    }

    private static string NormalizeSmtValue(string raw)
    {
        if (Z3OutputRules.IsNegativeSmtTerm(raw))
        {
            return "-" + raw[3..^1].Trim();
        }

        if (BitVecSmt.TryDecodeModelValue(raw, out string decoded))
        {
            return decoded;
        }

        return raw;
    }
}
