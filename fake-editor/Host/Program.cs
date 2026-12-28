using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Runs the real plugin inside a stand-in for the Unity editor. Usage: Host <project folder>
Directory.SetCurrentDirectory(args[0]);
Directory.CreateDirectory("Assets");
typeof(Application).GetProperty("dataPath")!.SetValue(null, Path.GetFullPath("Assets"));
TypeCache.Game = Assembly.Load("Game");
var plugin = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Plugin.dll"));
var random = new Random();
var loads = 0;

void LoadPlugin()
{
    typeof(AssemblyReloadEvents).GetMethod("Fire", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, null);
    EditorApplication.ClearEvents();
    // A new context means new statics, exactly as after a script reload.
    var types = new AssemblyLoadContext($"scripts {++loads}", true).LoadFromStream(new MemoryStream(plugin)).GetTypes()
        .Where(t => t.GetCustomAttribute<InitializeOnLoadAttribute>() != null).OrderBy(_ => random.Next()); // Unity promises no order.
    foreach (var type in types) RuntimeHelpers.RunClassConstructor(type.TypeHandle);
}

EditorApplication.ReloadScripts = LoadPlugin;
AssetDatabase.Refresh();
EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects);
LoadPlugin();
Console.WriteLine("ready");

var commands = new BlockingCollection<string>();
new Thread(() =>
{
    while (Console.ReadLine() is { } line) commands.Add(line);
    commands.Add("quit");
}) { IsBackground = true }.Start();

while (true)
{
    EditorApplication.Tick();
    if (!commands.TryTake(out var command, 4)) continue;
    switch (command)
    {
        case "quit":
            EditorApplication.Quit();
            return;
        case "undo":
            Undo.PerformUndo();
            Console.WriteLine("done");
            break;
        case "undo-steps":
            Console.WriteLine(Undo.Count);
            break;
        case "culture":
            Console.WriteLine(1.5);
            break;
        case "loads":
            Console.WriteLine(loads);
            break;
        case "dialogs":
            Console.WriteLine(string.Join(" | ", AssetDatabase.Dialogs));
            break;
    }
}
