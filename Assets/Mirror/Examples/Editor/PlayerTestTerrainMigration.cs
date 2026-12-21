#if UNITY_EDITOR && UNITY_2018_3_OR_NEWER && !UNITY_2019_1_OR_NEWER
using System;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Mirror.Examples.Editor
{
    // The original PlayerTest terrain is a Unity 2019 binary asset. This
    // opt-in migration recreates its heightmap in the current editor rather
    // than overwriting the original asset with an unverified conversion.
    static class PlayerTestTerrainMigration
    {
        const string Folder = "Assets/Mirror/Examples/PlayerTest/PlayerTestScene/";
        const string ScenePath = "Assets/Mirror/Examples/PlayerTest/PlayerTestScene.unity";
        const string HeightmapPath = Folder + "PlayerTestHeightmap.bytes";
        const string LayerPath = Folder + "TerrainLayer2019.terrainlayer";
        const string OutputPath = Folder + "TerrainData2018.asset";
        const int Resolution = 513;
        const float HeightEncodingMaximum = 32766f;

        [MenuItem("Mirror/Migrate PlayerTest Terrain for Unity 2018")]
        static void Migrate()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                Debug.LogError("Exit play mode before migrating the PlayerTest terrain.");
                return;
            }

            TextAsset heightmap = AssetDatabase.LoadAssetAtPath<TextAsset>(HeightmapPath);
            if (heightmap == null || heightmap.bytes.Length != Resolution * Resolution * 2)
            {
                Debug.LogError("PlayerTest terrain migration could not read the expected heightmap: " + HeightmapPath);
                return;
            }

            TerrainData data = AssetDatabase.LoadAssetAtPath<TerrainData>(OutputPath);
            if (data == null && AssetDatabase.LoadMainAssetAtPath(OutputPath) != null)
            {
                Debug.LogError("PlayerTest terrain migration will not overwrite an existing asset: " + OutputPath);
                return;
            }

            if (data == null)
            {
                byte[] bytes = heightmap.bytes;
                float[,] heights = new float[Resolution, Resolution];
                for (int y = 0; y < Resolution; ++y)
                    for (int x = 0; x < Resolution; ++x)
                    {
                        int offset = 2 * (y * Resolution + x);
                        int encoded = bytes[offset] | (bytes[offset + 1] << 8);
                        heights[y, x] = Mathf.Clamp01(encoded / HeightEncodingMaximum);
                    }

                data = new TerrainData
                {
                    heightmapResolution = Resolution,
                    size = new Vector3(1000f, 10f, 1000f),
                    alphamapResolution = 512,
                    baseMapResolution = 1024
                };
                data.SetHeights(0, 0, heights);

                TerrainLayer layer = AssetDatabase.LoadAssetAtPath<TerrainLayer>(LayerPath);
                if (layer != null)
                {
                    data.terrainLayers = new[] { layer };
                    float[,,] alpha = new float[512, 512, 1];
                    for (int y = 0; y < 512; ++y)
                        for (int x = 0; x < 512; ++x)
                            alpha[y, x, 0] = 1f;
                    data.SetAlphamaps(0, 0, alpha);
                }
                else
                {
                    Debug.LogWarning("PlayerTest terrain layer could not be loaded. Assign a compatible TerrainLayer in the Terrain inspector.");
                }

                AssetDatabase.CreateAsset(data, OutputPath);
                AssetDatabase.SaveAssets();
            }

            Scene scene = SceneManager.GetSceneByPath(ScenePath);
            bool openedHere = !scene.IsValid() || !scene.isLoaded;
            if (openedHere)
                scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Additive);

            bool closeOpenedScene = false;
            try
            {
                Terrain terrain = scene.GetRootGameObjects()
                    .SelectMany(root => root.GetComponentsInChildren<Terrain>(true))
                    .FirstOrDefault(candidate => candidate.gameObject.name == "Terrain");
                if (terrain == null)
                {
                    Debug.LogError("PlayerTest scene has no Terrain object to migrate.");
                    return;
                }

                Undo.RecordObject(terrain, "Migrate PlayerTest terrain");
                terrain.terrainData = data;
                TerrainCollider terrainCollider = terrain.GetComponent<TerrainCollider>();
                if (terrainCollider != null)
                {
                    Undo.RecordObject(terrainCollider, "Migrate PlayerTest terrain collider");
                    terrainCollider.terrainData = data;
                }
                EditorSceneManager.MarkSceneDirty(scene);

                if (openedHere)
                {
                    if (!EditorSceneManager.SaveScene(scene))
                    {
                        Debug.LogError("PlayerTest terrain was migrated, but the scene could not be saved; it has been left open.");
                        return;
                    }
                    closeOpenedScene = true;
                    Debug.Log("PlayerTest terrain migrated. Inspect the scene and regenerate baked lighting if needed.");
                }
                else
                {
                    Debug.Log("PlayerTest terrain migrated in the open scene. Save the scene to keep the change and inspect the result.");
                }
            }
            catch (Exception exception)
            {
                Debug.LogError("PlayerTest terrain migration failed: " + exception);
            }
            finally
            {
                if (openedHere && closeOpenedScene)
                    EditorSceneManager.CloseScene(scene, true);
            }
        }
    }
}
#endif
