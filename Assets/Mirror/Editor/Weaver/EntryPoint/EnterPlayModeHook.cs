#if !UNITY_2020_3_OR_NEWER
// make sure we weaved successfully when entering play mode.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Compilation;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Mirror
{
    public class EnterPlayModeSettingsCheck : MonoBehaviour
    {
        [InitializeOnLoadMethod]
        static void OnInitializeOnLoad()
        {
            // Hook this event to see if we have a good weave every time
            // user attempts to enter play mode or tries to do a build
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        static void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            // Per Unity docs, this fires "when exiting edit mode before the Editor is in play mode".
            // This doesn't fire when closing the editor.
            if (state == PlayModeStateChange.ExitingEditMode)
            {
                // Do not mistake previously built assemblies for a successful
                // reweave while the current project still has compiler errors.
                if (EditorUtility.scriptCompilationFailed || EditorApplication.isCompiling)
                {
                    Debug.LogError("Can't enter play mode until compilation succeeds.");
                    EditorApplication.isPlaying = false;
                    return;
                }

                // Check if last weave result was successful
                if (!SessionState.GetBool("MIRROR_WEAVE_SUCCESS", false))
                {
                    // Last weave result was a failure...try to weave again
                    // Faults will show in the console that may have been cleared by "Clear on Play"
                    SessionState.SetBool("MIRROR_WEAVE_SUCCESS", true);
                    Weaver.CompilationFinishedHook.WeaveExistingAssemblies();

                    // Did that clear things up for us?
                    if (!SessionState.GetBool("MIRROR_WEAVE_SUCCESS", false))
                    {
                        // Nope, still failed, and console has the issues logged
                        Debug.LogError("Can't enter play mode until weaver issues are resolved.");
                        EditorApplication.isPlaying = false;
                        return;
                    }
                }

                // The session flag alone does not prove the bootstrap exists or
                // contains generated serializers (for example after a partial import).
                if (!Weaver.CompilationFinishedHook.HasWovenBootstrap())
                {
                    Debug.LogError("Can't enter play mode: Mirror's legacy serializer bootstrap is missing or was not woven. Resolve compilation errors and use Mirror/Reweave Assemblies.");
                    EditorApplication.isPlaying = false;
                }
            }
        }
    }

    // Report compilation and editor-weaver failures before building. Unity
    // 2018 catches callback exceptions, so a logged failure must not be
    // assumed to abort a non-strict build.
    public class LegacyWeaverBuildCheck : IPreprocessBuildWithReport
    {
        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
#if !UNITY_2019_1_OR_NEWER
            // Unity 2018 catches exceptions thrown by both preprocess and
            // post-script-DLL callbacks. Strict builds are safer because Unity
            // treats logged callback errors as build failures in that mode.
            if (report != null && (report.summary.options & BuildOptions.StrictMode) == 0)
                Debug.LogWarning("Mirror's legacy player weaver: Unity 2018 may continue after build callback errors. Use BuildOptions.StrictMode and check the build report before distributing a player.");
#endif
            if (EditorUtility.scriptCompilationFailed || EditorApplication.isCompiling ||
                !SessionState.GetBool("MIRROR_WEAVE_SUCCESS", false) ||
                !Weaver.CompilationFinishedHook.HasWovenBootstrap())
                throw new BuildFailedException("Mirror compilation or weaving failed or is incomplete. Resolve errors, then use Mirror/Reweave Assemblies before building.");
        }
    }

#if UNITY_2018_3_OR_NEWER
    // Player DLLs are compiled separately from the editor assemblies. Weave
    // the actual build inputs after Unity creates them, before stripping and
    // IL2CPP. The report identifies the active build's files, avoiding stale
    // files in a hard-coded staging directory.
    public class LegacyPlayerAssemblyWeaver : IPostBuildPlayerScriptDLLs
    {
        public int callbackOrder => 0;

        public void OnPostBuildPlayerScriptDLLs(BuildReport report)
        {
            if (report == null)
                throw new BuildFailedException("Mirror cannot locate the player assembly build report.");

            UnityEditor.Compilation.Assembly[] playerAssemblies = CompilationPipeline.GetAssemblies(AssembliesType.Player);
            HashSet<string> scriptNames = new HashSet<string>(playerAssemblies.Select(assembly => assembly.name), StringComparer.OrdinalIgnoreCase);
            string[] files = report.files
                .Where(file => file.role == "ManagedLibrary" && !string.IsNullOrEmpty(file.path) && File.Exists(file.path))
                .Select(file => file.path)
                .Where(path => scriptNames.Contains(Path.GetFileNameWithoutExtension(path)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            // Do not silently ship editor assemblies, a stale staging folder,
            // or a player without the generated core serializers.
            string[] mirrors = files.Where(path => string.Equals(Path.GetFileName(path), "Mirror.dll", StringComparison.OrdinalIgnoreCase)).ToArray();
            string[] bootstraps = files.Where(path => string.Equals(Path.GetFileName(path), "Mirror.LegacyBootstrap.dll", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (mirrors.Length != 1 || bootstraps.Length != 1)
                throw new BuildFailedException("Mirror could not identify the current player's runtime and bootstrap assemblies in the build report.");

            HashSet<string> dependencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (BuildFile file in report.files)
                if (!string.IsNullOrEmpty(file.path) && File.Exists(file.path))
                    dependencies.Add(Path.GetDirectoryName(Path.GetFullPath(file.path)));
            foreach (UnityEditor.Compilation.Assembly assembly in playerAssemblies)
                foreach (string reference in assembly.compiledAssemblyReferences)
                    if (!string.IsNullOrEmpty(reference))
                        dependencies.Add(Path.GetDirectoryName(Path.GetFullPath(reference)));
            dependencies.Add(Path.GetDirectoryName(Path.GetFullPath(mirrors[0])));

            // Weaver processes base NetworkBehaviours from referenced project
            // assemblies, so weave dependencies before assemblies that use them.
            Dictionary<string, string> pathsByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in files)
            {
                string name = Path.GetFileNameWithoutExtension(path);
                if (pathsByName.ContainsKey(name))
                    throw new BuildFailedException($"Mirror found multiple player assemblies named {name} in the build report.");
                pathsByName.Add(name, path);
            }
            Dictionary<string, UnityEditor.Compilation.Assembly> assembliesByName = playerAssemblies.ToDictionary(assembly => assembly.name, StringComparer.OrdinalIgnoreCase);
            HashSet<string> visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<string> orderedPaths = new List<string>();
            void Visit(string name)
            {
                if (visited.Contains(name) || !pathsByName.ContainsKey(name)) return;
                if (!visiting.Add(name))
                    throw new BuildFailedException($"Mirror found a cycle in player assembly references involving {name}.");
                if (assembliesByName.TryGetValue(name, out UnityEditor.Compilation.Assembly assembly))
                    foreach (UnityEditor.Compilation.Assembly reference in assembly.assemblyReferences)
                        Visit(reference.name);
                visiting.Remove(name);
                visited.Add(name);
                orderedPaths.Add(pathsByName[name]);
            }
            foreach (string name in pathsByName.Keys)
                Visit(name);

            foreach (string path in orderedPaths)
            {
                if (string.Equals(path, mirrors[0], StringComparison.OrdinalIgnoreCase))
                    continue; // Mirror.dll is registered by the bootstrap instead.

                try
                {
                    if (!Weaver.CompilationFinishedHook.WeaveFromFile(path, dependencies.ToArray()))
                        throw new BuildFailedException($"Mirror could not weave player assembly {path}. See the console for details.");
                }
                catch (BuildFailedException) { throw; }
                catch (Exception exception)
                {
                    throw new BuildFailedException($"Mirror could not weave player assembly {path}: {exception}");
                }
            }

            if (!Weaver.CompilationFinishedHook.HasWovenBootstrap(bootstraps[0]))
                throw new BuildFailedException("Mirror's player bootstrap was not woven; the player cannot initialize its message serializers.");
        }
    }
#endif
}
#endif
