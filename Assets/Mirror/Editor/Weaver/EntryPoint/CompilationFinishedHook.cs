// for Unity 2020+ we use ILPostProcessor.
// only automatically invoke it for older versions.
#if !UNITY_2020_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.CecilX;
using Mono.CecilX.Cil;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;
using UnityAssembly = UnityEditor.Compilation.Assembly;

namespace Mirror.Weaver
{
    public static class CompilationFinishedHook
    {
        // needs to be the same as Weaver.MirrorAssemblyName!
        const string MirrorRuntimeAssemblyName = "Mirror";
        const string MirrorWeaverAssemblyName = "Unity.Mirror.CodeGen";

        // global weaver define so that tests can use it
        internal static Weaver weaver;

        // delegate for subscription to Weaver warning messages
        public static Action<string> OnWeaverWarning;
        // delete for subscription to Weaver error messages
        public static Action<string> OnWeaverError;

        // controls whether Weaver errors are reported direct to the Unity console (tests enable this)
        public static bool UnityLogEnabled = true;

        [InitializeOnLoadMethod]
        public static void OnInitializeOnLoad()
        {
            CompilationPipeline.assemblyCompilationFinished += OnCompilationFinished;

            // We only need to run this once per session
            // after that, all assemblies will be weaved by the event
            if (!SessionState.GetBool("MIRROR_WEAVED", false))
            {
                // reset session flag
                SessionState.SetBool("MIRROR_WEAVED", true);
                SessionState.SetBool("MIRROR_WEAVE_SUCCESS", true);

                WeaveExistingAssemblies();
            }
        }

        public static void WeaveExistingAssemblies()
        {
            // Generated base-class members must exist before dependent
            // assemblies are processed, including on the initial editor load.
            UnityAssembly[] assemblies = CompilationPipeline.GetAssemblies();
            HashSet<string> visited = new HashSet<string>();
            void WeaveWithReferences(UnityAssembly assembly)
            {
                if (assembly == null || !visited.Add(assembly.name)) return;
                foreach (UnityAssembly reference in assembly.assemblyReferences)
                    WeaveWithReferences(reference);
                if (File.Exists(assembly.outputPath))
                    OnCompilationFinished(assembly.outputPath, new CompilerMessage[0]);
            }
            foreach (UnityAssembly assembly in assemblies)
                WeaveWithReferences(assembly);

#if UNITY_2019_3_OR_NEWER
            EditorUtility.RequestScriptReload();
#else
            UnityEditorInternal.InternalEditorUtility.RequestScriptReload();
#endif
        }

        // An editor session flag alone cannot show whether the bootstrap was
        // actually included and woven. Inspect the editor assembly before a
        // build; player assembly processing still requires verification.
        internal static bool HasWovenBootstrap()
        {
            Assembly bootstrap = FindCompilationPipelineAssembly("Mirror.LegacyBootstrap");
            return bootstrap != null && HasWovenBootstrap(bootstrap.outputPath);
        }

        internal static bool HasWovenBootstrap(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return false;

            try
            {
                using (AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(path))
                {
                    TypeDefinition generated = assembly.MainModule.GetType("Mirror.GeneratedNetworkCode");
                    MethodDefinition initializer = generated?.Methods.FirstOrDefault(method =>
                        method.Name == "InitReadWriters" && method.IsStatic && method.HasBody);
                    if (initializer == null)
                        return false;

                    // An initializer alone is not enough: this bootstrap must
                    // register the core message used by the runtime fuse.
                    bool RegistersReadyMessage(string genericType, string fieldName) =>
                        initializer.Body.Instructions.Any(instruction =>
                            instruction.OpCode == OpCodes.Stsfld &&
                            instruction.Operand is FieldReference field &&
                            field.Name == fieldName &&
                            field.DeclaringType is GenericInstanceType instance &&
                            instance.ElementType.FullName == genericType &&
                            instance.GenericArguments.Count == 1 &&
                            instance.GenericArguments[0].FullName == "Mirror.ReadyMessage");
                    return RegistersReadyMessage("Mirror.Reader`1", "read") &&
                           RegistersReadyMessage("Mirror.Writer`1", "write");
                }
            }
            catch (Exception exception)
            {
                Debug.LogError($"Unable to inspect Mirror legacy bootstrap: {exception.Message}");
                return false;
            }
        }

        [MenuItem("Mirror/Reweave Assemblies")]
        public static void ReweaveAssembliesFromMenu()
        {
            if (EditorUtility.scriptCompilationFailed || EditorApplication.isCompiling || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                Debug.LogError("Stop play mode and resolve compilation errors before reweaving.");
                return;
            }

            SessionState.SetBool("MIRROR_WEAVE_SUCCESS", true);
            WeaveExistingAssemblies();
        }

        static Assembly FindCompilationPipelineAssembly(string assemblyName) =>
            CompilationPipeline.GetAssemblies().FirstOrDefault(assembly => assembly.name == assemblyName);

        static bool CompilerMessagesContainError(CompilerMessage[] messages) =>
            messages.Any(msg => msg.type == CompilerMessageType.Error);

        public static void OnCompilationFinished(string assemblyPath, CompilerMessage[] messages)
        {
            // Do nothing if there were compile errors on the target
            if (CompilerMessagesContainError(messages))
            {
                SessionState.SetBool("MIRROR_WEAVE_SUCCESS", false);
                Debug.Log("Weaver: stop because compile errors on target");
                return;
            }

            // Should not run on the editor only assemblies (test ones still need to be weaved)
            if (assemblyPath.Contains("-Editor") || 
                (assemblyPath.Contains(".Editor") && !assemblyPath.Contains(".Tests")))
            {
                return;
            }

            // skip Mirror.dll because CompilationFinishedHook can't weave itself.
            // this would cause a sharing violation.
            // skip the code generation assembly too.
            string assemblyName = Path.GetFileNameWithoutExtension(assemblyPath);
            if (assemblyName == MirrorRuntimeAssemblyName || assemblyName == MirrorWeaverAssemblyName)
            {
                return;
            }

            // The compilation callback also runs for Unity and unrelated user
            // assemblies. The weaver requires a Mirror reference; processing an
            // unrelated assembly would report a spurious missing-Mirror error.
            Assembly targetAssembly = FindCompilationPipelineAssembly(assemblyName);
            if (targetAssembly != null &&
                !targetAssembly.assemblyReferences.Any(reference => reference.name == MirrorRuntimeAssemblyName) &&
                !targetAssembly.compiledAssemblyReferences.Any(
                    path => Path.GetFileNameWithoutExtension(path) == MirrorRuntimeAssemblyName))
                return;

            // find Mirror.dll
            Assembly mirrorAssembly = FindCompilationPipelineAssembly(MirrorRuntimeAssemblyName);
            if (mirrorAssembly == null)
            {
                SessionState.SetBool("MIRROR_WEAVE_SUCCESS", false);
                Debug.LogError("Failed to find Mirror runtime assembly");
                return;
            }

            string mirrorRuntimeDll = mirrorAssembly.outputPath;
            if (!File.Exists(mirrorRuntimeDll))
            {
                // this is normal, it happens with any assembly that is built before mirror
                // such as unity packages or your own assemblies
                // those don't need to be weaved
                // if any assembly depends on mirror, then it will be built after
                return;
            }

            // find UnityEngine.CoreModule.dll
            string unityEngineCoreModuleDLL = UnityEditorInternal.InternalEditorUtility.GetEngineCoreModuleAssemblyPath();
            if (string.IsNullOrEmpty(unityEngineCoreModuleDLL))
            {
                SessionState.SetBool("MIRROR_WEAVE_SUCCESS", false);
                Debug.LogError("Failed to find UnityEngine assembly");
                return;
            }

            HashSet<string> dependencyPaths = GetDependencyPaths(assemblyPath);
            dependencyPaths.Add(Path.GetDirectoryName(mirrorRuntimeDll));
            dependencyPaths.Add(Path.GetDirectoryName(unityEngineCoreModuleDLL));

            bool success;
            try
            {
                success = WeaveFromFile(assemblyPath, dependencyPaths.ToArray());
            }
            catch (Exception exception)
            {
                success = false;
                if (UnityLogEnabled) Debug.LogError($"Weaver could not process {assemblyPath}: {exception}");
                OnWeaverError?.Invoke($"Weaver could not process {assemblyPath}: {exception}");
            }

            if (!success)
            {
                // Prevent entering play mode with a partially woven project.
                SessionState.SetBool("MIRROR_WEAVE_SUCCESS", false);
                if (UnityLogEnabled) Debug.LogError($"Weaving failed for {assemblyPath}");
            }
        }

        static HashSet<string> GetDependencyPaths(string assemblyPath)
        {
            // build directory list for later asm/symbol resolving using CompilationPipeline refs
            HashSet<string> dependencyPaths = new HashSet<string>
            {
                Path.GetDirectoryName(assemblyPath)
            };
            foreach (Assembly assembly in CompilationPipeline.GetAssemblies())
            {
                if (assembly.outputPath == assemblyPath)
                {
                    // Project assemblies and precompiled plugins are exposed
                    // through separate lists by Unity's compilation pipeline.
                    foreach (UnityAssembly reference in assembly.assemblyReferences)
                    {
                        dependencyPaths.Add(Path.GetDirectoryName(reference.outputPath));
                    }
                    foreach (string reference in assembly.compiledAssemblyReferences)
                    {
                        dependencyPaths.Add(Path.GetDirectoryName(reference));
                    }
                }
            }

            return dependencyPaths;
        }
        // helper function to invoke Weaver with an AssemblyDefinition from a
        // file path, with dependencies added.
        internal static bool WeaveFromFile(string assemblyPath, string[] dependencies)
        {
            // Symbol files are optional in player builds and custom projects.
            // Preserve debug information when present, but allow assemblies
            // compiled without symbols to be woven too.
            bool hasSymbols = File.Exists(Path.ChangeExtension(assemblyPath, ".pdb")) ||
                              File.Exists(assemblyPath + ".mdb");
            using (DefaultAssemblyResolver asmResolver = new DefaultAssemblyResolver())
            using (AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(assemblyPath, new ReaderParameters{ ReadWrite = true, ReadSymbols = hasSymbols, AssemblyResolver = asmResolver }))
            {
                // Unity can pass Mirror to the compiler for predefined
                // assemblies even when no script actually uses it. Roslyn then
                // omits the unused reference from the compiled assembly.
                if (!assembly.MainModule.AssemblyReferences.Any(reference => reference.Name == MirrorRuntimeAssemblyName))
                    return true;

                // Resolve the target and its build inputs before editor-side
                // assemblies, so player builds do not pick up editor DLLs with
                // the same names. Unity 2018 stores managed framework and
                // editor modules separately from UnityEngine.CoreModule.
                asmResolver.AddSearchDirectory(Path.GetDirectoryName(assemblyPath));

                // add dependencies
                if (dependencies != null)
                {
                    foreach (string path in dependencies)
                    {
                        if (!string.IsNullOrEmpty(path))
                            asmResolver.AddSearchDirectory(path);
                    }
                }
                string[] fallbackDirectories =
                {
                    Helpers.UnityEngineDllDirectoryName(),
                    Path.GetDirectoryName(typeof(UnityEditor.Editor).Assembly.Location),
                    Path.GetDirectoryName(typeof(object).Assembly.Location)
                };
                foreach (string path in fallbackDirectories)
                    if (!string.IsNullOrEmpty(path))
                        asmResolver.AddSearchDirectory(path);

                // create weaver with logger
                weaver = new Weaver(new CompilationFinishedLogger());
                if (weaver.Weave(assembly, asmResolver, out bool modified))
                {
                    // write changes to file if modified
                    if (modified)
                        assembly.Write(new WriterParameters{WriteSymbols = hasSymbols});

                    return true;
                }
                return false;
            }
        }
    }
}
#endif
