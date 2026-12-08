// Assets/Editor/WorldBuilder.cs
// Menu: Tools > ROVR > Generate All Worlds
// Builds House, Plain, Maze and the practice area into one scene. Each sits 200m from the others —
// far past any raycast, navmesh, or visual range, so there's no way to walk,
// see, or path from one into another. Re-running replaces the existing worlds.
using UnityEngine;
using UnityEditor;

public static class WorldBuilder
{
    [MenuItem("Tools/ROVR/Generate All Worlds")]
    static void GenerateAll()
    {
        HouseGenerator.Generate(new Vector3(0, 0, 0));
        PlainGenerator.Generate(new Vector3(200, 0, 0));
        MazeGenerator.Generate(new Vector3(0, 0, 200));
        PracticeGenerator.Generate(new Vector3(-200, 0, 0)); // PLACEHOLDER practice area
    }

    // The same for the House: -executeMethod WorldBuilder.RebuildHouseInMainScene
    public static void RebuildHouseInMainScene()
    {
        var scene = UnityEditor.SceneManagement.EditorSceneManager.OpenScene("Assets/main.unity");
        var old = GameObject.Find("House");
        Vector3 at = old != null ? old.transform.position : Vector3.zero;
        HouseGenerator.Generate(at);
        UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene);
        Debug.Log("[WorldBuilder] House rebuilt at " + at + " and main.unity saved");
        CollisionCheck.Check(out string summary).ForEach(p => Debug.LogWarning("[ROVR collision] " + p));
        Debug.Log("[WorldBuilder] " + summary);
    }

    // Rebuilds only the Maze in Assets/main.unity, where it was, and saves the scene. For the command line
    // (the Editor closed):
    //   Unity -batchmode -quit -projectPath . -executeMethod WorldBuilder.RebuildMazeInMainScene -logFile maze.log
    public static void RebuildMazeInMainScene()
    {
        var scene = UnityEditor.SceneManagement.EditorSceneManager.OpenScene("Assets/main.unity");
        var old = GameObject.Find("Maze");
        Vector3 at = old != null ? old.transform.position : new Vector3(0, 0, 200);
        MazeGenerator.Generate(at);
        UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene);
        Debug.Log("[WorldBuilder] Maze rebuilt at " + at + " and main.unity saved");
    }
}
