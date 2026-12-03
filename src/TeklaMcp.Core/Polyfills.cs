// Polyfills so that modern C# features (init accessors, records) compile on netstandard2.0.
// ReSharper disable once CheckNamespace
namespace System.Runtime.CompilerServices
{
    internal static class IsExternalInit
    {
    }
}
