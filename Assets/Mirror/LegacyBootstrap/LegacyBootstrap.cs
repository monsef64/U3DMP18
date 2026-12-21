#if !UNITY_2020_3_OR_NEWER
namespace Mirror
{
    // The legacy compilation hook cannot rewrite the loaded Mirror assembly.
    // A message in a separate assembly makes the weaver generate an initializer
    // there, registering Mirror's built-in readers, writers, and messages too.
    internal struct LegacyBootstrapMessage : NetworkMessage { }
}
#endif
