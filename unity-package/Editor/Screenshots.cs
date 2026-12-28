using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace UnityMcp
{
    internal static class Screenshots
    {
        private const string Mime = "image/jpeg";

        public static object Take(JObject p)
        {
            var size = (int?)p["size"] ?? 1024;
            switch ((string)p["view"])
            {
                case "object":
                    return Result(Orbit((string)p["path"], size), "Seen from the front (-Z), right (+X); below: top (+Y), at an angle");
                case "scene":
                    var view = SceneView.lastActiveSceneView;
                    if (view == null) throw new CommandException("No scene view is open.");
                    // The view's own camera, because a copy would lack its post-processing. Unity only moves it along when the
                    // view repaints, which does not happen in the background.
                    view.camera.transform.rotation = view.rotation;
                    view.camera.transform.position = view.pivot - view.rotation * Vector3.forward * view.cameraDistance;
                    return Result(Render(view.camera, size, size * 9 / 16), "Scene view");
                default:
                    if (EditorApplication.isPlaying)
                    {
                        var capture = CaptureGame(size);
                        return new Pending
                        {
                            Poll = () =>
                            {
                                var jpg = capture();
                                return jpg == null ? null : Result(jpg, "Game view while playing");
                            },
                        };
                    }
                    var main = Camera.main != null ? Camera.main : Camera.allCameras.FirstOrDefault();
                    if (main == null) throw new CommandException("No open scene has an enabled camera.");
                    return Result(Render(main, size, size * 9 / 16), $"Camera {main.name}, without screen space overlay UI");
            }
        }

        /// <summary>
        /// Captures what the player sees, including UI. Unity writes the file at the end of a later frame, so call the
        /// returned function on each update until it returns the image.
        /// </summary>
        public static Func<byte[]> CaptureGame(int size)
        {
            Directory.CreateDirectory(Bridge.StateDir);
            var file = Path.Combine(Bridge.StateDir, $"capture-{Guid.NewGuid():N}.png");
            ScreenCapture.CaptureScreenshot(file);
            var deadline = EditorApplication.timeSinceStartup + 10;
            return () =>
            {
                if (EditorApplication.timeSinceStartup > deadline)
                    throw new CommandException("The game view did not render. It must be open and visible in the editor.");
                if (!File.Exists(file)) return null;
                byte[] png;
                try
                {
                    png = File.ReadAllBytes(file);
                }
                catch (IOException)
                {
                    return null; // Still being written.
                }
                var full = new Texture2D(2, 2);
                try
                {
                    // A partly written PNG lacks its end marker.
                    if (png.Length < 12 || png[png.Length - 8] != 'I' || png[png.Length - 7] != 'E' || !full.LoadImage(png)) return null;
                    File.Delete(file);
                    return Shrink(full, size);
                }
                finally
                {
                    Object.DestroyImmediate(full);
                }
            };
        }

        private static JToken Result(byte[] jpg, string info) => new JObject
        {
            ["image"] = Convert.ToBase64String(jpg),
            ["mime"] = Mime,
            ["shows"] = info,
        };

        private static byte[] Orbit(string path, int size)
        {
            var target = Scenes.FindAnywhere(path) ?? Scenes.Require(Scenes.Get(null), path);
            var renderers = target.GetComponentsInChildren<Renderer>();
            if (renderers.Length == 0) throw new CommandException($"{path} has nothing visible (no active renderers).");
            var bounds = renderers[0].bounds;
            foreach (var renderer in renderers) bounds.Encapsulate(renderer.bounds);

            var tile = size / 2;
            var sheet = new Texture2D(tile * 2, tile * 2, TextureFormat.RGB24, false);
            var show = HideOthers(renderers);
            try
            {
                return WithCamera(camera =>
                {
                    var radius = Mathf.Max(bounds.extents.magnitude, 0.01f);
                    var distance = radius / Mathf.Sin(camera.fieldOfView * 0.5f * Mathf.Deg2Rad) * 1.1f;
                    camera.clearFlags = CameraClearFlags.SolidColor;
                    camera.backgroundColor = new Color(0.35f, 0.37f, 0.4f);
                    camera.nearClipPlane = Mathf.Max(distance - radius * 1.05f, 0.001f);
                    camera.farClipPlane = distance + radius * 1.05f;

                    var directions = new[] { Vector3.back, Vector3.right, Vector3.up, new Vector3(1, 0.8f, -1).normalized };
                    for (var i = 0; i < directions.Length; i++)
                    {
                        camera.transform.position = bounds.center + directions[i] * distance;
                        camera.transform.rotation =
                            Quaternion.LookRotation(-directions[i], directions[i] == Vector3.up ? Vector3.forward : Vector3.up);
                        RenderInto(camera, tile, tile, sheet, i % 2 * tile, (1 - i / 2) * tile);
                    }
                    return sheet.EncodeToJPG(85);
                });
            }
            finally
            {
                show();
                Object.DestroyImmediate(sheet);
            }
        }

        /// <summary>Keeps the surroundings out of the picture. Returns what shows them again; nothing of this is saved.</summary>
        private static Action HideOthers(Renderer[] shown)
        {
            var roots = Scenes.Open().SelectMany(s => s.GetRootGameObjects()).ToArray();
            var keep = new HashSet<Renderer>(shown);
            var others = roots.SelectMany(r => r.GetComponentsInChildren<Renderer>())
                .Where(r => !r.forceRenderingOff && !keep.Contains(r)).ToArray();
            var terrains = roots.SelectMany(r => r.GetComponentsInChildren<Terrain>())
                .Select(t => (terrain: t, ground: t.drawHeightmap, plants: t.drawTreesAndFoliage)).ToArray();
            foreach (var renderer in others) renderer.forceRenderingOff = true;
            foreach (var t in terrains) t.terrain.drawHeightmap = t.terrain.drawTreesAndFoliage = false;
            return () =>
            {
                foreach (var renderer in others) renderer.forceRenderingOff = false;
                foreach (var t in terrains)
                {
                    t.terrain.drawHeightmap = t.ground;
                    t.terrain.drawTreesAndFoliage = t.plants;
                }
            };
        }

        private static byte[] WithCamera(Func<Camera, byte[]> render)
        {
            var holder = new GameObject("UnityMcpCamera") { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                var camera = holder.AddComponent<Camera>();
                camera.enabled = false;
                return render(camera);
            }
            finally
            {
                Object.DestroyImmediate(holder);
            }
        }

        private static byte[] Render(Camera camera, int width, int height)
        {
            var image = new Texture2D(width, height, TextureFormat.RGB24, false);
            try
            {
                RenderInto(camera, width, height, image, 0, 0);
                return image.EncodeToJPG(85);
            }
            finally
            {
                Object.DestroyImmediate(image);
            }
        }

        private static void RenderInto(Camera camera, int width, int height, Texture2D image, int x, int y)
        {
            var target = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var previous = camera.targetTexture;
            try
            {
                camera.targetTexture = target;
                camera.Render();
                ReadInto(target, image, x, y);
            }
            finally
            {
                camera.targetTexture = previous;
                RenderTexture.ReleaseTemporary(target);
            }
        }

        private static byte[] Shrink(Texture2D full, int size)
        {
            var scale = Mathf.Min(1f, size / (float)Mathf.Max(full.width, full.height));
            var width = Mathf.Max(1, Mathf.RoundToInt(full.width * scale));
            var height = Mathf.Max(1, Mathf.RoundToInt(full.height * scale));
            var target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var image = new Texture2D(width, height, TextureFormat.RGB24, false);
            try
            {
                Graphics.Blit(full, target);
                ReadInto(target, image, 0, 0);
                return image.EncodeToJPG(85);
            }
            finally
            {
                RenderTexture.ReleaseTemporary(target);
                Object.DestroyImmediate(image);
            }
        }

        private static void ReadInto(RenderTexture source, Texture2D image, int x, int y)
        {
            var active = RenderTexture.active;
            RenderTexture.active = source;
            image.ReadPixels(new Rect(0, 0, source.width, source.height), x, y);
            image.Apply();
            RenderTexture.active = active;
        }
    }
}
