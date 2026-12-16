using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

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
/// Invokes the local <c>z3</c> SMT solver over stdin/stdout with SHA-256 content-addressed caching.
/// </summary>
public sealed class Z3Solver
{
    private readonly string _z3Executable;
    private readonly int _timeoutSeconds;
    private readonly ConcurrentDictionary<string, Z3Verdict> _cache = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="Z3Solver"/> class.
    /// </summary>
    /// <param name="z3Executable">Executable name or path for Z3 (defaults to <c>z3</c> on <c>PATH</c>).</param>
    /// <param name="timeoutSeconds">Per-query solver timeout in seconds.</param>
    public Z3Solver(string z3Executable = "z3", int timeoutSeconds = 10)
    {
        _z3Executable = z3Executable;
        _timeoutSeconds = BudgetRules.ClampTimeoutSeconds(timeoutSeconds, 1, 120);
    }

    /// <summary>
    /// Executes an SMT-LIB2 query checking whether a negated verification condition is unsatisfiable.
    /// </summary>
    /// <param name="smtScript">Complete SMT-LIB2 script ending with <c>(check-sat)</c> (and optional <c>(get-model)</c>).</param>
    /// <returns>A structured <see cref="Z3Verdict"/>.</returns>
    public Z3Verdict Check(string smtScript)
    {
        ArgumentNullException.ThrowIfNull(smtScript);

        string cacheKey = ComputeHash(smtScript);
        if (_cache.TryGetValue(cacheKey, out Z3Verdict? cached))
        {
            return cached with { FromCache = true };
        }

        Z3Verdict verdict = ExecuteZ3(smtScript);
        if (verdict.Status == Z3Status.Proved)
        {
            _cache[cacheKey] = verdict;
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

        if (string.Equals(first, "unsat", StringComparison.Ordinal))
        {
            return new Z3Verdict(Z3Status.Proved, new Dictionary<string, string>(StringComparer.Ordinal), stdout.Trim());
        }

        if (string.Equals(first, "sat", StringComparison.Ordinal))
        {
            Dictionary<string, string> assignments = ParseModelAssignments(lines);
            return new Z3Verdict(Z3Status.Counterexample, assignments, stdout.Trim());
        }

        return new Z3Verdict(Z3Status.Unknown, new Dictionary<string, string>(StringComparer.Ordinal), stdout.Trim());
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

            process.StandardInput.Write(smtScript);
            process.StandardInput.Close();

            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();

            if (!process.WaitForExit((_timeoutSeconds + 5) * 1000))
            {
                process.Kill(entireProcessTree: true);
                return new Z3Verdict(Z3Status.Unknown, new Dictionary<string, string>(StringComparer.Ordinal), "z3 timed out.");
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
            if (name.StartsWith("fp_", StringComparison.Ordinal))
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
        if (defineLine.EndsWith(')') && defineLine.Count(static c => c == '(') == defineLine.Count(static c => c == ')'))
        {
            int lastSpace = defineLine.LastIndexOf(' ');
            return lastSpace > 0 ? defineLine[(lastSpace + 1)..^1].Trim() : null;
        }

        if (lineIndex + 1 < lines.Length)
        {
            string next = lines[lineIndex + 1].Trim();
            if (next.EndsWith(')'))
            {
                next = next[..^1].Trim();
            }

            return NormalizeNegativeSmt(next);
        }

        return null;
    }

    private static string NormalizeNegativeSmt(string raw)
    {
        if (raw.StartsWith("(- ", StringComparison.Ordinal) && raw.EndsWith(')'))
        {
            return "-" + raw[3..^1].Trim();
        }

        return raw;
    }

    private static string ComputeHash(string input)
    {
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes);
    }
}
