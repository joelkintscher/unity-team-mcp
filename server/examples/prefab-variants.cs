// Create a prefab variant, and list, apply and revert what an instance overrides
var folder = "Assets/Examples";
Directory.CreateDirectory(folder);
var original = GameObject.CreatePrimitive(PrimitiveType.Cube);
var prefab = PrefabUtility.SaveAsPrefabAssetAndConnect(original, folder + "/Crate.prefab", InteractionMode.AutomatedAction);

// Saving an instance of a prefab as another prefab makes a variant.
var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
instance.transform.localScale = Vector3.one * 2;
var variant = PrefabUtility.SaveAsPrefabAsset(instance, folder + "/BigCrate.prefab");
Object.DestroyImmediate(instance);

// "original" is an instance now. Its position and name are always its own; everything else counts as an override.
var collider = original.GetComponent<BoxCollider>();
collider.isTrigger = true;
PrefabUtility.RecordPrefabInstancePropertyModifications(collider); // Needed after a change by code without Undo.
original.AddComponent<Rigidbody>().mass = 5;
var changes = PrefabUtility.GetObjectOverrides(original).Select(c => c.instanceObject.GetType().Name).ToArray();
var added = PrefabUtility.GetAddedComponents(original);
added[0].Apply(folder + "/Crate.prefab", InteractionMode.AutomatedAction); // The variant inherits it.
PrefabUtility.RevertObjectOverride(collider, InteractionMode.AutomatedAction);
var left = PrefabUtility.HasPrefabInstanceAnyOverrides(original, false);
Object.DestroyImmediate(original);
return new
{
    type = PrefabUtility.GetPrefabAssetType(variant).ToString(), changes, added = added.Count, left,
    inherited = AssetDatabase.LoadAssetAtPath<GameObject>(folder + "/BigCrate.prefab").GetComponent<Rigidbody>() != null,
};
