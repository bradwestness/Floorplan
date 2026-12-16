using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Lazily emits a <see cref="CSharpCompilation"/> once into a collectible <see cref="AssemblyLoadContext"/>
/// so multiple example-table and <c>#### Fuzz</c> executions within a single verification run share one PE emit.
/// </summary>
internal sealed class EmittedCoreAssembly(CSharpCompilation compilation) : IDisposable
{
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
            using var peStream = new MemoryStream();
            EmitResult emitResult = _compilation.Emit(peStream);
            if (!emitResult.Success)
            {
                List<string> errorMessages = [];
                foreach (Diagnostic diagnostic in emitResult.Diagnostics)
                {
                    if (diagnostic.Severity == DiagnosticSeverity.Error)
                    {
                        errorMessages.Add(diagnostic.GetMessage(CultureInfo.InvariantCulture));
                    }
                }

                _emitError = string.Join("; ", errorMessages);
            }
            else
            {
                peStream.Position = 0;
                var context = new CollectibleCoreContext();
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

    private sealed class CollectibleCoreContext() : AssemblyLoadContext(isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName) => null;
    }
}
