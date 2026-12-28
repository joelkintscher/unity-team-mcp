// Install a package, or tell which version is installed
using UnityEditor.PackageManager;
var id = "com.unity.ai.navigation"; // With a version: "com.unity.ai.navigation@2.0.0"
var list = Client.List(offlineMode: true, includeIndirectDependencies: true);
while (!list.IsCompleted) await System.Threading.Tasks.Task.Yield();
var installed = list.Result.FirstOrDefault(p => p.name == id.Split('@')[0]);
if (installed != null) return new { installed.name, installed.version, state = "installed already" };

var add = Client.Add(id); // Scripts are compiled again afterwards, which may end this code before it can answer.
while (!add.IsCompleted) await System.Threading.Tasks.Task.Yield();
if (add.Status == StatusCode.Failure) throw new Exception(add.Error.message);
return new { add.Result.name, add.Result.version, state = "added" };
