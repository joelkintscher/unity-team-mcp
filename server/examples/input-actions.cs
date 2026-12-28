// Create an Input System asset with actions, bindings and a WASD composite
using UnityEngine.InputSystem;
var asset = ScriptableObject.CreateInstance<InputActionAsset>();
var player = asset.AddActionMap("Player");
var move = player.AddAction("Move", InputActionType.Value, expectedControlLayout: "Vector2");
move.AddCompositeBinding("2DVector").With("Up", "<Keyboard>/w").With("Down", "<Keyboard>/s").With("Left", "<Keyboard>/a").With("Right", "<Keyboard>/d");
move.AddBinding("<Gamepad>/leftStick");
var jump = player.AddAction("Jump", InputActionType.Button);
jump.AddBinding("<Keyboard>/space");
jump.AddBinding("<Gamepad>/buttonSouth");

// The file is JSON with an importer of its own, so AssetDatabase.CreateAsset does not work.
Directory.CreateDirectory("Assets/Examples");
var file = "Assets/Examples/Controls.inputactions";
File.WriteAllText(file, asset.ToJson());
AssetDatabase.ImportAsset(file);
var imported = AssetDatabase.LoadAssetAtPath<InputActionAsset>(file);
return new { actions = imported.actionMaps[0].actions.Select(a => a.name), bindings = imported.actionMaps[0].bindings.Count };
