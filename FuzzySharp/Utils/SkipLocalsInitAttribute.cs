#if !NET5_0_OR_GREATER
namespace System.Runtime.CompilerServices;

// Compiler-recognized polyfill: the C# compiler omits the localsinit flag for
// members carrying an attribute with this name, on any target runtime.
[AttributeUsage(AttributeTargets.Module | AttributeTargets.Class | AttributeTargets.Struct
    | AttributeTargets.Constructor | AttributeTargets.Method | AttributeTargets.Property
    | AttributeTargets.Event | AttributeTargets.Interface, Inherited = false)]
internal sealed class SkipLocalsInitAttribute : Attribute
{
}
#endif
