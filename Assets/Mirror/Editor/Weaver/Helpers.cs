using System.IO;
using System.Linq;
using Mono.CecilX;

namespace Mirror.Weaver
{
    static class Helpers
    {
        public static string UnityEngineDllDirectoryName()
        {
            // Location is a filesystem path on Windows, macOS and Linux;
            // CodeBase is a file URI and cannot be passed to Cecil as a path.
            return Path.GetDirectoryName(typeof(UnityEngine.Object).Assembly.Location);
        }

        public static bool IsEditorAssembly(AssemblyDefinition currentAssembly)
        {
            // we want to add the [InitializeOnLoad] attribute if it's available
            // -> usually either 'UnityEditor' or 'UnityEditor.CoreModule'
            return currentAssembly.MainModule.AssemblyReferences.Any(assemblyReference =>
                assemblyReference.Name.StartsWith(nameof(UnityEditor))
            );
        }
    }
}
