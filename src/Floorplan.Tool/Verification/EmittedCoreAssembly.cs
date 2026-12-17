using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Lazily emits a <see cref="CSharpCompilation"/> once into a collectible <see cref="AssemblyLoadContext"/>
/// so multiple example-table and <c>#### Fuzz</c> executions within a single verification run share one PE emit,
/// and validates/resolves transitive in-memory <see cref="CompilationReference"/> dependencies on demand.
/// </summary>
internal sealed class EmittedCoreAssembly(CSharpCompilation compilation) : IDisposable
{
    private sealed record CachedDependencyEmit(byte[]? PeBytes, string? EmitError);

    private static readonly ConditionalWeakTable<Compilation, Lazy<CachedDependencyEmit>> DependencyPeCache = [];

    private readonly CSharpCompilation _compilation = compilation;
    private CollectibleCoreContext? _loadContext;
    private Assembly? _assembly;
    private string? _emitError;
    private bool _attempted;
    private bool _disposed;

    public int EmitCount { get; private set; }

    public bool TryGetAssembly(out Assembly? assembly, out string? emitError)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!_attempted)
        {
            _attempted = true;
            EmitCount++;
            Dictionary<string, Compilation> dependencyCompilations = CollectDependencyCompilations(_compilation);
            if (!TryPreEmitDependencies(dependencyCompilations, out Dictionary<string, byte[]>? dependencyBytes, out string? depError)
                || dependencyBytes is null)
            {
                _emitError = depError;
            }
            else
            {
                using var peStream = new MemoryStream();
                EmitResult emitResult = _compilation.Emit(peStream);
                if (!emitResult.Success)
                {
                    _emitError = FormatEmitErrors(emitResult);
                }
                else
                {
                    peStream.Position = 0;
                    var context = new CollectibleCoreContext(dependencyBytes);
                    try
                    {
                        Assembly loaded = context.LoadFromStream(peStream);
                        _loadContext = context;
                        _assembly = loaded;
                    }
                    catch
                    {
                        context.Unload();
                        throw;
                    }
                }
            }
        }

        assembly = _assembly;
        emitError = _emitError;
        return assembly is not null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _assembly = null;
        if (_loadContext is not null)
        {
            _loadContext.Unload();
            _loadContext = null;
        }
    }

    private static bool TryPreEmitDependencies(
        Dictionary<string, Compilation> dependencyCompilations,
        out Dictionary<string, byte[]>? dependencyBytes,
        out string? error)
    {
        var resolved = new Dictionary<string, byte[]>(dependencyCompilations.Count, StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, Compilation> kv in dependencyCompilations.OrderBy(static p => p.Key, StringComparer.Ordinal))
        {
            CachedDependencyEmit emitted = GetOrEmitDependencyPe(kv.Value);
            if (emitted.PeBytes is null)
            {
                dependencyBytes = null;
                error = $"Referenced project '{kv.Key}' failed to emit: {emitted.EmitError}";
                return false;
            }

            resolved[kv.Key] = emitted.PeBytes;
        }

        dependencyBytes = resolved;
        error = null;
        return true;
    }

    private static Dictionary<string, Compilation> CollectDependencyCompilations(Compilation root)
    {
        var byName = new Dictionary<string, Compilation>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<Compilation>(ReferenceEqualityComparer.Instance);
        var queue = new Queue<Compilation>();
        visited.Add(root);
        queue.Enqueue(root);

        while (queue.Count > 0)
        {
            Compilation current = queue.Dequeue();
            foreach (MetadataReference reference in current.References)
            {
                if (reference is CompilationReference compRef && visited.Add(compRef.Compilation))
                {
                    if (!string.IsNullOrWhiteSpace(compRef.Compilation.AssemblyName)
                        && !byName.ContainsKey(compRef.Compilation.AssemblyName))
                    {
                        byName[compRef.Compilation.AssemblyName] = compRef.Compilation;
                    }

                    queue.Enqueue(compRef.Compilation);
                }
            }
        }

        return byName;
    }

    private static CachedDependencyEmit GetOrEmitDependencyPe(Compilation dependency)
    {
        Lazy<CachedDependencyEmit> lazy = DependencyPeCache.GetValue(
            dependency,
            static comp => new Lazy<CachedDependencyEmit>(() => EmitDependencyPe(comp), LazyThreadSafetyMode.ExecutionAndPublication));
        return lazy.Value;
    }

    private static CachedDependencyEmit EmitDependencyPe(Compilation dependency)
    {
        using var peStream = new MemoryStream();
        EmitResult result = dependency.Emit(peStream);
        return result.Success
            ? new CachedDependencyEmit(peStream.ToArray(), null)
            : new CachedDependencyEmit(null, FormatEmitErrors(result));
    }

    private static string FormatEmitErrors(EmitResult emitResult)
    {
        List<string> errorMessages = [];
        foreach (Diagnostic diagnostic in emitResult.Diagnostics)
        {
            if (diagnostic.Severity == DiagnosticSeverity.Error)
            {
                errorMessages.Add(diagnostic.GetMessage(CultureInfo.InvariantCulture));
            }
        }

        return string.Join("; ", errorMessages);
    }

    private sealed class CollectibleCoreContext(
        IReadOnlyDictionary<string, byte[]> dependencyBytes) : AssemblyLoadContext(isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (assemblyName.Name is string name
                && dependencyBytes.TryGetValue(name, out byte[]? peBytes))
            {
                using var stream = new MemoryStream(peBytes, writable: false);
                return LoadFromStream(stream);
            }

            return null;
        }
    }
}
