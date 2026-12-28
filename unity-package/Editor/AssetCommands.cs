using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace UnityMcp
{
    /// <summary>Finding, creating and changing assets.</summary>
    internal static class AssetCommands
    {
        public static JToken Find(JObject p)
        {
            var folder = ((string)p["folder"] ?? "Assets").TrimEnd('/');
            if (!AssetDatabase.IsValidFolder(folder)) throw new CommandException($"There is no folder \"{folder}\".");
            var limit = (int?)p["limit"] ?? 100;
            var paths = AssetDatabase.FindAssets((string)p["search"] ?? "", new[] { folder })
                .Select(AssetDatabase.GUIDToAssetPath).Distinct()
                .Where(path => !AssetDatabase.IsValidFolder(path)).OrderBy(path => path).ToArray();
            return new JObject
            {
                ["assets"] = new JArray(paths.Take(limit).Select(path => $"{path} ({TypeOf(path)})")),
                ["omitted"] = Mathf.Max(0, paths.Length - limit),
            };
        }

        public static object Usages(JObject p)
        {
            var asset = Existing((string)p["asset"]);
            var limit = (int?)p["limit"] ?? 100;
            return new Pending
            {
                Poll = () =>
                {
                    if (!UsageIndex.Ready()) return null;
                    var users = UsageIndex.UsersOf(asset);
                    var result = new JObject
                    {
                        ["asset"] = asset,
                        ["type"] = TypeOf(asset),
                        ["usedByCount"] = users.Count,
                        ["usedBy"] = new JArray(users.Take(limit)),
                        ["uses"] = new JArray(AssetDatabase.GetDependencies(asset, false).Where(d => d != asset).Take(limit)),
                    };
                    if (asset.Contains("/Resources/")) result["hint"] = "It lies in a Resources folder, so scripts may also load it by name.";
                    else if (asset.EndsWith(".cs")) result["hint"] = "Only scenes, prefabs and assets are listed. Search the scripts for uses in code.";
                    return result;
                },
            };
        }

        public static object Edit(JObject p)
        {
            EditorCommands.RequireEditMode();
            var ops = ((JArray)p["ops"]).Cast<JObject>().ToArray();
            var needsIndex = ops.Any(op => (string)op["op"] == "delete" && !((bool?)op["force"] ?? false));
            return new Pending { Poll = () => needsIndex && !UsageIndex.Ready() ? null : ApplyAll(ops) };
        }

        private static JToken ApplyAll(JObject[] ops)
        {
            // Assets that are deleted together may use each other.
            var deleted = ops.Where(op => (string)op["op"] == "delete").Select(op => ((string)op["asset"]).TrimEnd('/')).ToArray();
            var results = new JArray();
            for (var i = 0; i < ops.Length; i++)
            {
                try
                {
                    results.Add(Apply(ops[i], deleted));
                }
                catch (Exception e)
                {
                    var reason = e is CommandException ? e.Message : $"{e.GetType().Name}: {e.Message}";
                    var before = i == 0 ? "Nothing was changed." : $"The {i} operation(s) before it took effect.";
                    throw new CommandException($"ops[{i}] ({ops[i]["op"]}): {reason} {before}");
                }
            }
            return new JObject { ["results"] = results };
        }

        private static JToken Apply(JObject op, string[] deleted)
        {
            var asset = (string)op["asset"];
            var values = op["values"] as JObject ?? new JObject();
            switch ((string)op["op"])
            {
                case "create_material":
                {
                    var path = New(asset, ".mat");
                    var name = (string)op["shader"];
                    var shader = name == null ? DefaultShader() : Shader.Find(name);
                    if (shader == null) throw new CommandException($"There is no shader \"{name}\".");
                    var material = new Material(shader);
                    SetMaterial(material, values);
                    AssetDatabase.CreateAsset(material, path);
                    return $"{path} ({shader.name})";
                }
                case "create_asset":
                {
                    var path = New(asset, ".asset");
                    var type = ScriptableType((string)op["type"]);
                    var created = ScriptableObject.CreateInstance(type);
                    SetSerialized(created, values);
                    AssetDatabase.CreateAsset(created, path);
                    return $"{path} ({type.Name})";
                }
                case "set":
                {
                    var path = Existing(asset);
                    if ((bool?)op["importer"] ?? false)
                    {
                        var importer = AssetImporter.GetAtPath(path);
                        foreach (var pair in values) SetImporter(importer, pair.Key, pair.Value);
                        importer.SaveAndReimport();
                        return path;
                    }
                    var target = AssetDatabase.LoadMainAssetAtPath(path);
                    if (target is GameObject || target is SceneAsset)
                        throw new CommandException("Change prefabs and scenes with unity_edit.");
                    if (!AssetDatabase.IsOpenForEdit(target)) throw new CommandException($"{path} cannot be edited.");
                    if (target is Material material) SetMaterial(material, values);
                    else SetSerialized(target, values);
                    EditorUtility.SetDirty(target);
                    AssetDatabase.SaveAssetIfDirty(target);
                    return path;
                }
                case "copy":
                {
                    var path = Existing(asset);
                    var to = New((string)op["to"], Path.GetExtension(path));
                    if (!AssetDatabase.CopyAsset(path, to)) throw new CommandException($"Could not copy to {to}.");
                    return to;
                }
                case "move":
                {
                    var path = Existing(asset);
                    var to = AssetDatabase.IsValidFolder(path) ? NewFolderPath((string)op["to"]) : New((string)op["to"], Path.GetExtension(path));
                    var problem = AssetDatabase.MoveAsset(path, to);
                    if (problem != "") throw new CommandException(problem);
                    return to;
                }
                case "delete":
                {
                    var path = Existing(asset);
                    var open = Scenes.Open().FirstOrDefault(s => Contains(path, s.path));
                    if (open.IsValid()) throw new CommandException($"{open.path} is open. Open another scene with replace first.");
                    if (!((bool?)op["force"] ?? false))
                    {
                        // A folder is in use if anything outside of it uses something inside.
                        var contents = AssetDatabase.IsValidFolder(path)
                            ? AssetDatabase.FindAssets("", new[] { path }).Select(AssetDatabase.GUIDToAssetPath)
                            : new[] { path };
                        var users = contents.SelectMany(UsageIndex.UsersOf).Distinct()
                            .Where(u => !deleted.Any(d => Contains(d, u))).ToArray();
                        if (users.Length > 0)
                            throw new CommandException(
                                $"{path} is still used by {string.Join(", ", users.Take(10))}{(users.Length > 10 ? $" and {users.Length - 10} more" : "")}. " +
                                "Change those first, or pass force.");
                    }
                    if (!AssetDatabase.MoveAssetToTrash(path)) throw new CommandException($"Could not delete {path}.");
                    return $"{path} (in the trash)";
                }
                default:
                    throw new CommandException("Unknown operation. Update the Unity package and the MCP server together.");
            }
        }

        public static JToken Inspect(string asset, bool importer)
        {
            var path = Existing(asset);
            var target = importer ? AssetImporter.GetAtPath(path) : AssetDatabase.LoadMainAssetAtPath(path);
            if (target == null) throw new CommandException($"{path} could not be loaded.");
            var result = new JObject { ["asset"] = path, ["type"] = target.GetType().Name };
            if (target is GameObject) result["hint"] = "This is a prefab. Look inside with the prefab parameter of unity_hierarchy and unity_inspect.";
            else if (target is Material material)
            {
                result["shader"] = material.shader.name;
                result["renderQueue"] = material.renderQueue;
                result["keywords"] = new JArray(material.shaderKeywords);
                result["properties"] = ReadMaterial(material);
            }
            else result["properties"] = SceneReader.Properties(target);
            return result;
        }

        // ---- Materials ----

        private static Shader DefaultShader()
        {
            var pipeline = GraphicsSettings.currentRenderPipeline;
            var shader = pipeline != null ? pipeline.defaultShader : null;
            return shader != null ? shader : Shader.Find("Standard");
        }

        private static JObject ReadMaterial(Material material)
        {
            var shader = material.shader;
            var json = new JObject();
            for (var i = 0; i < shader.GetPropertyCount(); i++)
            {
                if ((shader.GetPropertyFlags(i) & ShaderPropertyFlags.HideInInspector) != 0) continue;
                var name = shader.GetPropertyName(i);
                switch (shader.GetPropertyType(i))
                {
                    case ShaderPropertyType.Color:
                        var c = material.GetColor(name);
                        json[name] = new JArray(c.r, c.g, c.b, c.a);
                        break;
                    case ShaderPropertyType.Vector:
                        var v = material.GetVector(name);
                        json[name] = new JArray(v.x, v.y, v.z, v.w);
                        break;
                    case ShaderPropertyType.Int:
                        json[name] = material.GetInteger(name);
                        break;
                    case ShaderPropertyType.Texture:
                        var texture = material.GetTexture(name);
                        json[name] = texture == null ? null : new JObject { ["asset"] = AssetDatabase.GetAssetPath(texture) };
                        break;
                    default:
                        json[name] = material.GetFloat(name);
                        break;
                }
            }
            return json;
        }

        private static void SetMaterial(Material material, JObject values)
        {
            foreach (var pair in values)
            {
                try
                {
                    SetMaterial(material, pair.Key, pair.Value);
                }
                catch (Exception e) when (Values.IsMismatch(e))
                {
                    throw new CommandException($"{pair.Value} does not fit {pair.Key}.");
                }
            }
        }

        private static void SetMaterial(Material material, string name, JToken value)
        {
            switch (name)
            {
                case "color":
                    material.color = Values.Color(value);
                    return;
                case "mainTexture":
                    material.mainTexture = Texture(value);
                    return;
                case "renderQueue":
                    material.renderQueue = (int)value;
                    return;
            }

            var shader = material.shader;
            var index = shader.FindPropertyIndex(name);
            if (index < 0)
            {
                // Keywords switch shader features and are written in capitals, e.g. _EMISSION.
                if (value.Type != JTokenType.Boolean || name != name.ToUpperInvariant())
                    throw new CommandException($"{shader.name} has no property \"{name}\". See unity_inspect.");
                if ((bool)value) material.EnableKeyword(name);
                else material.DisableKeyword(name);
                // URP derives the keyword from these flags whenever it imports the material.
                if (name == "_EMISSION")
                    material.globalIlluminationFlags = (bool)value
                        ? MaterialGlobalIlluminationFlags.BakedEmissive
                        : MaterialGlobalIlluminationFlags.EmissiveIsBlack;
                return;
            }
            switch (shader.GetPropertyType(index))
            {
                case ShaderPropertyType.Color:
                    material.SetColor(name, Values.Color(value));
                    break;
                case ShaderPropertyType.Vector:
                    var n = Values.Numbers(value, 4);
                    material.SetVector(name, new Vector4(n[0], n[1], n[2], n[3]));
                    break;
                case ShaderPropertyType.Int:
                    material.SetInteger(name, (int)value);
                    break;
                case ShaderPropertyType.Texture:
                    material.SetTexture(name, Texture(value));
                    break;
                default:
                    material.SetFloat(name, (float)value);
                    break;
            }
        }

        private static Texture Texture(JToken value)
        {
            if (value.Type == JTokenType.Null) return null;
            var path = value is JObject o ? (string)o["asset"] : null;
            var texture = path == null ? null : AssetDatabase.LoadAssetAtPath<Texture>(path);
            if (texture == null) throw new CommandException($"{value} is not a texture. Use {{\"asset\": \"Assets/...\"}} or null.");
            return texture;
        }

        // ---- Helpers ----

        private static void SetSerialized(Object target, JObject values)
        {
            using (var serialized = new SerializedObject(target))
            {
                foreach (var pair in values) Values.Write(Values.Find(serialized, pair.Key), pair.Value);
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        /// <summary>Prefers the names known from scripts, e.g. textureType: "Sprite"; the serialized ones are bare numbers.</summary>
        private static void SetImporter(AssetImporter importer, string name, JToken value)
        {
            var property = importer.GetType().GetProperty(name);
            if (property == null || !property.CanWrite)
            {
                SetSerialized(importer, new JObject { [name] = value });
                return;
            }
            try
            {
                property.SetValue(importer, Values.Convert(value, property.PropertyType));
            }
            catch (Exception e) when (Values.IsMismatch(e))
            {
                var options = property.PropertyType.IsEnum ? $" It takes: {string.Join(", ", Enum.GetNames(property.PropertyType))}." : "";
                throw new CommandException($"{value} does not fit {name}.{options}");
            }
        }

        private static Type ScriptableType(string name)
        {
            var found = TypeCache.GetTypesDerivedFrom<ScriptableObject>()
                .Where(t => !t.IsAbstract && !t.IsGenericType && (t.FullName == name || t.Name == name)).ToArray();
            var exact = found.Where(t => t.FullName == name).ToArray();
            if (exact.Length == 1) return exact[0];
            if (found.Length == 1) return found[0];
            throw new CommandException(found.Length == 0
                ? $"There is no ScriptableObject type \"{name}\". Is the script compiled? See unity_compile."
                : $"\"{name}\" is ambiguous: {string.Join(", ", found.Select(t => t.FullName))}.");
        }

        private static bool Contains(string fileOrFolder, string path) => path == fileOrFolder || path.StartsWith(fileOrFolder + "/");

        private static string TypeOf(string path) => AssetDatabase.GetMainAssetTypeAtPath(path)?.Name ?? "unknown";

        private static string Existing(string path)
        {
            path = (path ?? "").Replace('\\', '/').TrimEnd('/');
            if (!path.StartsWith("Assets/") || path.Split('/').Contains(".."))
                throw new CommandException($"\"{path}\" must be a path below Assets/.");
            if (string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets)))
                throw new CommandException($"There is no asset at \"{path}\". If the file is new, run unity_compile to import it.");
            return path;
        }

        private static string New(string path, string extension)
        {
            path = EditorCommands.AssetPath(path, extension);
            if (File.Exists(path)) throw new CommandException($"{path} already exists.");
            EnsureFolder(path.Substring(0, path.LastIndexOf('/')));
            return path;
        }

        private static string NewFolderPath(string path)
        {
            path = EditorCommands.AssetPath(path?.TrimEnd('/'), "");
            if (Directory.Exists(path)) throw new CommandException($"{path} already exists.");
            EnsureFolder(path.Substring(0, path.LastIndexOf('/')));
            return path;
        }

        /// <summary>Creates folders through the AssetDatabase, which has to know them before it puts assets there.</summary>
        public static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder)) return;
            var slash = folder.LastIndexOf('/');
            EnsureFolder(folder.Substring(0, slash));
            AssetDatabase.CreateFolder(folder.Substring(0, slash), folder.Substring(slash + 1));
        }
    }
}
