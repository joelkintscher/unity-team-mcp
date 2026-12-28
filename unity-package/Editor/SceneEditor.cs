using System;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityMcp
{
    internal static class SceneEditor
    {
        private const string UndoName = "Agent edit";

        public static JToken Edit(JObject p)
        {
            EditorCommands.RequireEditMode();
            var ops = (JArray)p["ops"];
            return p["prefab"] != null ? EditPrefab((string)p["prefab"], ops) : EditScene(Scenes.Get((string)p["scene"]), ops);
        }

        /// <summary>Loads a prefab on its own, without showing it in the editor.</summary>
        public static JToken InPrefab(string path, Func<Scene, JToken> work)
        {
            path = EditorCommands.AssetPath(path, ".prefab");
            if (!File.Exists(path)) throw new CommandException($"There is no prefab at \"{path}\".");
            var root = PrefabUtility.LoadPrefabContents(path);
            try
            {
                return work(root.scene);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }

        private static JToken EditPrefab(string path, JArray ops)
        {
            var stage = PrefabStageUtility.GetCurrentPrefabStage();
            if (stage != null && stage.assetPath == path && stage.scene.isDirty)
                throw new CommandException($"The user has unsaved changes in {path}. Ask them to save or close it.");
            return InPrefab(path, scene =>
            {
                var root = scene.GetRootGameObjects()[0];
                var group = StartUndoGroup();
                try
                {
                    var results = ApplyAll(ops, op =>
                    {
                        var kind = (string)op["op"];
                        if (kind.StartsWith("save_")) throw new CommandException("A prefab is saved automatically.");
                        if ((kind == "delete" || kind == "rename") && Scenes.Find(scene, (string)op["path"]) == root)
                            throw new CommandException("The root object of a prefab lives and is named as its file. Use unity_edit_assets to delete or move it.");
                        var result = Apply(scene, op);
                        if (scene.rootCount != 1)
                            throw new CommandException($"Everything in this prefab must be below \"{root.name}\".");
                        return result;
                    });
                    PrefabUtility.SaveAsPrefabAsset(root, path, out var saved);
                    if (!saved) throw new CommandException($"Could not save {path}.");
                    return new JObject { ["prefab"] = path, ["results"] = results };
                }
                finally
                {
                    // The loaded copy goes away, so its undo steps must not stay behind.
                    Revert(group);
                }
            });
        }

        private static JToken EditScene(Scene scene, JArray ops)
        {

            // Files cannot be undone, so nothing that can still fail may follow a save.
            var saving = false;
            foreach (var op in ops)
            {
                var isSave = ((string)op["op"]).StartsWith("save_");
                if (saving && !isSave) throw new CommandException("save_prefab and save_scene must come last. Nothing was changed.");
                saving = isSave;
            }

            var group = StartUndoGroup();
            JArray results;
            try
            {
                results = ApplyAll(ops, op => Apply(scene, op));
            }
            catch (CommandException)
            {
                Revert(group);
                throw;
            }
            Undo.CollapseUndoOperations(group);
            if (!saving) EditorSceneManager.MarkSceneDirty(scene);
            return new JObject { ["scene"] = scene.path, ["results"] = results };
        }

        private static JArray ApplyAll(JArray ops, Func<JObject, JToken> apply)
        {
            var results = new JArray();
            for (var i = 0; i < ops.Count; i++)
            {
                try
                {
                    results.Add(apply((JObject)ops[i]));
                }
                catch (Exception e)
                {
                    var reason = e is CommandException ? e.Message : $"{e.GetType().Name}: {e.Message}";
                    throw new CommandException($"ops[{i}] ({ops[i]["op"]}): {reason} All changes of this call were undone.");
                }
            }
            return results;
        }

        private static int StartUndoGroup()
        {
            Undo.IncrementCurrentGroup();
            Undo.SetCurrentGroupName(UndoName);
            return Undo.GetCurrentGroup();
        }

        private static void Revert(int group)
        {
            Undo.FlushUndoRecordObjects();
            Undo.RevertAllDownToGroup(group);
        }

        private static JToken Apply(Scene scene, JObject op)
        {
            var kind = (string)op["op"];
            if (kind == "create") return Create(scene, op);
            if (kind == "save_scene") return SaveScene(scene, (string)op["asset"]);

            var o = Scenes.Require(scene, (string)op["path"]);
            switch (kind)
            {
                case "delete":
                    Undo.DestroyObjectImmediate(o);
                    if (o != null) throw new CommandException("Unity did not allow deleting this object.");
                    return "deleted";
                case "rename":
                    Undo.RecordObject(o, UndoName);
                    o.name = (string)op["name"];
                    break;
                case "move":
                    var parentPath = (string)op["parent"];
                    var parent = string.IsNullOrEmpty(parentPath) ? null : Scenes.Require(scene, parentPath).transform;
                    if (parent != null && parent.IsChildOf(o.transform))
                        throw new CommandException("An object cannot be moved into itself.");
                    Undo.SetTransformParent(o.transform, parent, UndoName);
                    if (o.transform.parent != parent) throw new CommandException("Unity did not allow moving this object.");
                    break;
                case "transform":
                    Undo.RecordObject(o.transform, UndoName);
                    Place(o.transform, op);
                    break;
                case "object":
                    Undo.RecordObject(o, UndoName);
                    if (op["active"] != null) o.SetActive((bool)op["active"]);
                    if (op["layer"] != null) o.layer = Values.Layer((string)op["layer"]);
                    if (op["tag"] != null)
                    {
                        var tag = (string)op["tag"];
                        if (Array.IndexOf(UnityEditorInternal.InternalEditorUtility.tags, tag) < 0)
                            throw new CommandException($"There is no tag \"{tag}\".");
                        o.tag = tag;
                    }
                    break;
                case "add_component":
                    var added = AddComponent(o, (string)op["component"], op["values"] as JObject);
                    return $"{Scenes.PathOf(o.transform)}: {added.GetType().Name}";
                case "remove_component":
                    var removed = Scenes.RequireComponent(o, (string)op["component"]);
                    if (removed is Transform) throw new CommandException("A Transform cannot be removed.");
                    Undo.DestroyObjectImmediate(removed);
                    if (removed != null) throw new CommandException("Another component still requires it.");
                    return "removed";
                case "set":
                    SetValues(Scenes.RequireComponent(o, (string)op["component"]), (JObject)op["values"]);
                    break;
                case "save_prefab":
                    var asset = EditorCommands.AssetPath((string)op["asset"], ".prefab");
                    Directory.CreateDirectory(Path.GetDirectoryName(asset));
                    PrefabUtility.SaveAsPrefabAssetAndConnect(o, asset, InteractionMode.AutomatedAction, out var saved);
                    if (!saved) throw new CommandException($"Could not save {asset}.");
                    return asset;
                default:
                    throw new CommandException("Unknown operation. Update the Unity package and the MCP server together.");
            }
            // Keeps changes to prefab instances as overrides.
            PrefabUtility.RecordPrefabInstancePropertyModifications(o);
            PrefabUtility.RecordPrefabInstancePropertyModifications(o.transform);
            return Scenes.PathOf(o.transform);
        }

        private static JToken Create(Scene scene, JObject op)
        {
            var path = (string)op["path"];
            var slash = path.LastIndexOf('/');
            var name = path.Substring(slash + 1);
            var parent = slash < 0 ? null : Scenes.Require(scene, path.Substring(0, slash)).transform;
            if (name.EndsWith("]")) throw new CommandException("New objects take a plain name without [n].");
            if (Scenes.Find(scene, path) != null) throw new CommandException($"\"{path}\" already exists.");

            GameObject o;
            if (op["prefab"] != null)
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>((string)op["prefab"]);
                if (prefab == null) throw new CommandException($"There is no prefab at \"{op["prefab"]}\".");
                o = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
            }
            else
            {
                if (op["primitive"] != null)
                    o = GameObject.CreatePrimitive((PrimitiveType)Enum.Parse(typeof(PrimitiveType), (string)op["primitive"]));
                else if (parent is RectTransform)
                    o = new GameObject(name, typeof(RectTransform)) { layer = parent.gameObject.layer };
                else
                    o = new GameObject(name);
                SceneManager.MoveGameObjectToScene(o, scene);
            }
            // Registered first, so that a failure below removes the object again.
            Undo.RegisterCreatedObjectUndo(o, UndoName);
            o.name = name;
            if (parent != null) o.transform.SetParent(parent, false);
            Place(o.transform, op);
            if (op["components"] is JObject components)
                foreach (var component in components)
                {
                    // A prefab or primitive may bring it along already.
                    var present = Scenes.FindComponent(o, component.Key);
                    if (present != null) SetValues(present, (JObject)component.Value);
                    else AddComponent(o, component.Key, (JObject)component.Value);
                }
            return Scenes.PathOf(o.transform);
        }

        private static Component AddComponent(GameObject o, string type, JObject values)
        {
            var added = Undo.AddComponent(o, Scenes.ComponentType(type));
            if (added == null) throw new CommandException($"Unity did not allow adding {type}.");
            if (values != null) SetValues(added, values);
            return added;
        }

        private static void SetValues(Component component, JObject values)
        {
            using (var serialized = new SerializedObject(component))
            {
                foreach (var value in values) Values.Write(Values.Find(serialized, value.Key), value.Value);
                serialized.ApplyModifiedProperties();
            }
        }

        private static void Place(Transform t, JObject op)
        {
            if (op["position"] != null) t.localPosition = Values.Vector3(op["position"]);
            if (op["rotation"] != null) t.localEulerAngles = Values.Vector3(op["rotation"]);
            if (op["scale"] != null) t.localScale = Values.Vector3(op["scale"]);
        }

        private static JToken SaveScene(Scene scene, string asset)
        {
            var path = asset == null ? scene.path : EditorCommands.AssetPath(asset, ".unity");
            if (path == "") throw new CommandException("This scene was never saved; pass \"asset\".");
            if (path != scene.path && File.Exists(path)) throw new CommandException($"{path} already exists.");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            // Pending undo steps would mark the scene as changed again right after saving it.
            Undo.FlushUndoRecordObjects();
            if (!EditorSceneManager.SaveScene(scene, path)) throw new CommandException($"Could not save {path}.");
            return path;
        }
    }
}
