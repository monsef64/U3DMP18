# U3DMP18

A Unity multiplayer project based on [Mirror](https://github.com/MirrorNetworking/Mirror). The goal of this fork is to support **Unity 2018.4.36f1**, with Unity 2017 support considered separately if feasible.

## Compatibility status

The project is being ported to **Unity 2018.4.36f1**, but the migration is **not complete or verified**. Its settings and assets originated in Unity 2021.3.45f1; changing the editor version does not guarantee that those assets can be opened in 2018. Back up the project before opening it in an older editor. Unity 2017 support is not promised.

The in-progress port keeps the current Mirror source and targets Unity 2018's C# 7.3 compiler with the .NET 4.x scripting runtime and .NET 4.6 API compatibility profile. It uses 2018-style assembly references, project settings and player loop APIs, and adds a legacy weaver bootstrap for built-in message serializers. Because the legacy hook skips the loaded Mirror runtime assembly, its non-empty server callback methods have explicit server-active guards on older editors. The player settings use a 2018-era schema with compatible scalar settings retained; newer-only options and some platform-specific settings were dropped and should be reviewed before building. The legacy play-mode guard blocks play when weaving reports a failure or the generated bootstrap lacks the core `ReadyMessage` reader and writer registrations. Build callbacks report these failures, but Unity 2018 catches callback exceptions, so they must not be relied on to stop a non-strict build. The port also supplies an older-editor `TryGetComponent` fallback and uses `Time.time` for scaled time; this older clock has reduced precision in long-running sessions. Unity 2018 exposes only the default player loop, so installing Mirror's loop can replace other custom player-loop changes. The legacy weaver, settings, dependencies, scenes and multiplayer behavior still need verification in Unity 2018.

Example scenes and prefabs have had known UI component references adjusted for the 2018-era built-in UI assembly. Example scene lightmap settings, newer default transform and rigidbody records, scene roots, and self-contained materials have also been adapted to older serialized layouts; newer lighting settings are omitted and baked lighting may need to be regenerated in Unity 2018. Other serialized data may still need conversion, including the PlayerTest scene's 2019-era terrain asset. In Unity 2018, **Mirror > Migrate PlayerTest Terrain for Unity 2018** can recreate that sample's terrain from an extracted heightmap without overwriting the original; inspect the result and save the scene if it was already open. This migration is unverified. The TextMesh Pro package is included for the benchmark prefab; importing its essential resources may be required in the editor. If a previous weave failed, resolve compilation errors and use **Mirror > Reweave Assemblies** before building. A legacy build callback attempts to weave the player DLLs reported by Unity in dependency order and reports an error if it cannot find the runtime and bootstrap. Unity 2018 catches exceptions in build callbacks; use `BuildOptions.StrictMode` for scripted builds and inspect the build report and Console for errors before distributing a player. Strict-mode behavior and player builds are unverified. The bootstrap only fills serializer slots that are still empty, avoiding overwriting registrations that ran earlier; initializer ordering is also unverified.

SimpleWeb, Edgegap integrations and Multiplex have been removed from this fork. The remaining transports include KCP, threaded KCP, Telepathy, encryption variants and latency simulation; their behavior on Unity 2018 has not yet been verified.

## Repository layout

- `Assets/Mirror/Core` — networking runtime.
- `Assets/Mirror/Components` — networking components.
- `Assets/Mirror/Transports` — transport implementations.
- `Assets/Mirror/Editor` — editor integration and code generation.
- `Assets/Mirror/Examples` — sample projects and scenes, including `Basic/Scenes/MirrorBasic.unity`.
- `Assets/Mirror/Tests` — tests.
- `Packages` and `ProjectSettings` — Unity project configuration.

## Migration and verification

The intended primary target is Unity 2018.4.36f1. A successful port needs, at minimum:

1. Project settings and package dependencies that the target editor can load.
2. Compatible runtime, transport, editor and weaver code, including their dependencies.
3. An editor import and a clean compile, followed by the available tests.
4. A host and a separate client connecting, spawning and synchronizing objects, and disconnecting successfully in a built player.
5. A separate assessment and test run before claiming Unity 2017 compatibility.

The current CI workflow targets newer editor versions and does not establish compatibility with either target.

## Documentation and license

Mirror documentation: https://mirror-networking.gitbook.io/docs/ . Current upstream documentation may describe APIs newer than those eventually supported by this fork.

This repository is distributed under the [MIT License](LICENSE). Check the notices included with individual third-party dependencies as well.
