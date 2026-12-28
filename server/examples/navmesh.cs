// Bake a NavMesh, add an agent and test whether a target can be reached (package com.unity.ai.navigation)
using UnityEngine.AI;
using Unity.AI.Navigation;
var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
ground.name = "Ground";
ground.transform.localScale = new Vector3(3, 1, 3);
Undo.RegisterCreatedObjectUndo(ground, "NavMesh");
var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
wall.name = "Wall";
wall.transform.SetParent(ground.transform);
wall.transform.SetPositionAndRotation(new Vector3(0, 1, 0), Quaternion.identity);
wall.transform.localScale = new Vector3(0.5f, 2, 0.05f);

var surface = ground.AddComponent<NavMeshSurface>();
surface.collectObjects = CollectObjects.Children; // Or All, for the whole scene
surface.useGeometry = NavMeshCollectGeometry.PhysicsColliders;
surface.BuildNavMesh();
// The result must be an asset, or it is lost with the scene.
Directory.CreateDirectory("Assets/Examples");
AssetDatabase.CreateAsset(surface.navMeshData, "Assets/Examples/NavMesh.asset");

var enemy = GameObject.CreatePrimitive(PrimitiveType.Capsule);
enemy.name = "Enemy";
enemy.transform.position = new Vector3(0, 1, -8);
Undo.RegisterCreatedObjectUndo(enemy, "NavMesh");
var agent = enemy.AddComponent<NavMeshAgent>();
agent.speed = 3.5f;
agent.stoppingDistance = 1.5f;

var path = new NavMeshPath();
NavMesh.CalculatePath(new Vector3(0, 0, -8), new Vector3(0, 0, 8), NavMesh.AllAreas, path);
EditorSceneManager.MarkSceneDirty(ground.scene);
return new { path = path.status.ToString(), corners = path.corners.Length };
