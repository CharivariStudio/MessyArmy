// netstandard2.0 lacks what records and init-only setters compile against; the compiler only
// needs the type to exist.
namespace System.Runtime.CompilerServices
{
    /// <summary>The marker type init-only setters compile against; absent from netstandard2.0.</summary>
    internal static class IsExternalInit;
}
