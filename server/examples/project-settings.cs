// Add tags and layers, set which layers collide, and other project settings
var manager = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset")[0]);
void AddTag(string tag)
{
    if (UnityEditorInternal.InternalEditorUtility.tags.Contains(tag)) return;
    var tags = manager.FindProperty("tags");
    tags.InsertArrayElementAtIndex(tags.arraySize);
    tags.GetArrayElementAtIndex(tags.arraySize - 1).stringValue = tag;
}
int AddLayer(string layer)
{
    var layers = manager.FindProperty("layers");
    var known = Enumerable.Range(0, 32).ToList().FindIndex(i => layers.GetArrayElementAtIndex(i).stringValue == layer);
    if (known >= 0) return known;
    var free = Enumerable.Range(6, 26).First(i => layers.GetArrayElementAtIndex(i).stringValue == ""); // 0 to 5 are Unity's.
    layers.GetArrayElementAtIndex(free).stringValue = layer;
    return free;
}
AddTag("Pickup");
int projectile = AddLayer("Projectile"), trigger = AddLayer("TriggerOnly");
manager.ApplyModifiedProperties();
Physics.IgnoreLayerCollision(projectile, projectile, true);
Physics.IgnoreLayerCollision(projectile, trigger, true);
Time.fixedDeltaTime = 0.02f;
AssetDatabase.SaveAssets();
// Others: PlayerSettings, QualitySettings, Physics.gravity, EditorBuildSettings.scenes
return new { projectile = LayerMask.LayerToName(projectile), collides = !Physics.GetIgnoreLayerCollision(projectile, trigger) };
