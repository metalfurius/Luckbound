using System;
using System.IO;
using System.Linq;
using Luckbound.App;
using Luckbound.Gameplay.Combat;
using UnityEditor;
using UnityEngine;

namespace Luckbound.Editor
{
    /// <summary>Materializes the real C03 projectile input used by the F10 V7 diagnostic export.</summary>
    public static class F10TechnicalProjectileInputGenerator
    {
        public const string PrefabPath = "Assets/Luckbound/Prefabs/CombatArena/F10TechnicalProjectile.prefab";
        public const string PrefabName = "F10TechnicalProjectile";
        private const string PrefabFolder = "Assets/Luckbound/Prefabs/CombatArena";
        private const string ProjectileScriptPath = "Assets/Luckbound/Scripts/Gameplay/Combat/Projectile2D.cs";
        private const string ProjectileScriptGuid = "18b1875823264ff68dd66fc99a655623";
        private const string RequiredProjectRoot = "/tmp/luckbound-run/project";
        private const string RequiredCiRoute = "v7-projectile-input";
        private const float ColliderRadius = 0.12f;

        /// <summary>
        /// Creates one inactive root Projectile2D prefab through Unity Editor APIs. It never
        /// replaces a prefab, sidecar, or imported asset already present at the destination.
        /// </summary>
        public static void GenerateCreateOnly()
        {
            try
            {
                GameObject imported = Generate();
                string guid = AssetDatabase.AssetPathToGUID(PrefabPath);
                Debug.Log("F10 projectile materialized and validated at " +
                    AssetDatabase.GetAssetPath(imported) + " with GUID " + guid + ".");
            }
            catch (Exception exception)
            {
                Debug.LogError("F10 projectile materialization failed: " + exception);
                throw;
            }
        }

        private static GameObject Generate()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Projectile prefab generation is only allowed outside Play Mode.");

            ValidateCreateOnlyBoundary();
            var root = new GameObject(PrefabName);
            try
            {
                root.SetActive(false);
                root.transform.localPosition = Vector3.zero;
                root.transform.localRotation = Quaternion.identity;
                root.transform.localScale = Vector3.one;

                Rigidbody2D body = root.AddComponent<Rigidbody2D>();
                body.bodyType = RigidbodyType2D.Dynamic;
                body.gravityScale = 0f;
                body.constraints = RigidbodyConstraints2D.FreezeRotation;
                body.collisionDetectionMode = CollisionDetectionMode2D.Continuous;

                CircleCollider2D collider = root.AddComponent<CircleCollider2D>();
                collider.radius = ColliderRadius;
                collider.isTrigger = true;

                Projectile2D projectile = root.AddComponent<Projectile2D>();
                ValidatePrefabRoot(root, projectile);

                GameObject saved = PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
                string prefabFullPath = ProjectPath(PrefabPath);
                string metaFullPath = ProjectPath(PrefabPath + ".meta");
                if (saved == null || !File.Exists(prefabFullPath) || !File.Exists(metaFullPath))
                    throw new IOException("Unity did not persist the projectile prefab and its .meta sidecar.");

                AssetDatabase.ImportAsset(PrefabPath, ImportAssetOptions.ForceSynchronousImport);
                GameObject imported = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
                if (imported == null || !string.Equals(AssetDatabase.GetAssetPath(imported), PrefabPath, StringComparison.Ordinal))
                    throw new InvalidOperationException("Generated projectile prefab did not import at its exact path.");

                Projectile2D importedProjectile = imported.GetComponent<Projectile2D>();
                ValidatePrefabRoot(imported, importedProjectile);
                ValidateAssetGuid(metaFullPath);
                return imported;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        internal static void ValidatePrefabRoot(GameObject root, Projectile2D projectile)
        {
            if (root == null || !string.Equals(root.name, PrefabName, StringComparison.Ordinal) || root.activeSelf ||
                root.transform.parent != null || root.transform.localPosition != Vector3.zero ||
                root.transform.localRotation != Quaternion.identity || root.transform.localScale != Vector3.one ||
                root.transform.childCount != 0 || root.layer != 0 || root.tag != "Untagged" ||
                projectile == null || !ReferenceEquals(projectile.gameObject, root))
                throw new InvalidOperationException("Projectile prefab must be one inactive, unit-scale, default-layer root with Projectile2D on that root.");

            MonoScript projectileScript = MonoScript.FromMonoBehaviour(projectile);
            if (projectileScript == null || !string.Equals(AssetDatabase.GetAssetPath(projectileScript), ProjectileScriptPath, StringComparison.Ordinal) ||
                !string.Equals(AssetDatabase.AssetPathToGUID(ProjectileScriptPath), ProjectileScriptGuid, StringComparison.Ordinal))
                throw new InvalidOperationException("Projectile prefab must bind the real Projectile2D.cs script and its stable GUID.");

            Component[] components = root.GetComponents<Component>();
            Rigidbody2D body = root.GetComponent<Rigidbody2D>();
            CircleCollider2D circle = root.GetComponent<CircleCollider2D>();
            Collider2D[] colliders = root.GetComponents<Collider2D>();
            if (components.Length != 4 || components.Any(component => component == null) ||
                root.GetComponentsInChildren<Projectile2D>(true).Length != 1 ||
                root.GetComponentsInChildren<Rigidbody2D>(true).Length != 1 ||
                colliders.Length != 1 || circle == null || !ReferenceEquals(colliders[0], circle) ||
                !body || body.bodyType != RigidbodyType2D.Dynamic || !body.simulated || body.gravityScale != 0f ||
                body.constraints != RigidbodyConstraints2D.FreezeRotation ||
                body.collisionDetectionMode != CollisionDetectionMode2D.Continuous ||
                body.linearVelocity != Vector2.zero || body.angularVelocity != 0f ||
                !circle.enabled || !circle.isTrigger || !Mathf.Approximately(circle.radius, ColliderRadius) ||
                circle.offset != Vector2.zero)
                throw new InvalidOperationException("Projectile prefab must match the C03 runtime body and single 0.12-radius trigger fixture.");
        }

        private static void ValidateCreateOnlyBoundary()
        {
            string projectRoot = RequireCiProjectAndRoute();
            ApplicationBootstrapper.EnsureDiagnosticPathIsDisposable(projectRoot);

            string folderFullPath = ProjectPath(PrefabFolder);
            string folderMetaFullPath = ProjectPath(PrefabFolder + ".meta");
            if (!AssetDatabase.IsValidFolder(PrefabFolder) || !Directory.Exists(folderFullPath) ||
                !File.Exists(folderMetaFullPath))
                throw new DirectoryNotFoundException("The existing CombatArena prefab folder is required; the generator does not create folders.");

            string prefabFullPath = ProjectPath(PrefabPath);
            string metaFullPath = ProjectPath(PrefabPath + ".meta");
            if (HasDirectoryEntry(prefabFullPath) || HasDirectoryEntry(metaFullPath) ||
                AssetDatabase.IsValidFolder(PrefabPath) || AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath) != null)
                throw new IOException("Projectile destination already exists; preserving it without overwrite: " + PrefabPath);
        }

        private static bool HasDirectoryEntry(string absolutePath)
        {
            string parent = Path.GetDirectoryName(absolutePath);
            string entryName = Path.GetFileName(absolutePath);
            if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(entryName) || !Directory.Exists(parent))
                return false;

            return Directory.EnumerateFileSystemEntries(parent)
                .Any(entry => string.Equals(Path.GetFileName(entry), entryName, StringComparison.Ordinal));
        }

        private static string RequireCiProjectAndRoute()
        {
            if (!Application.isBatchMode || Application.platform != RuntimePlatform.LinuxEditor ||
                Application.isPlaying || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Projectile materialization requires batch-mode Linux Editor outside Play Mode.");

            string projectRoot = Environment.GetEnvironmentVariable("LUCKBOUND_F10_LINUX_PROJECT_ROOT");
            string normalizedProjectRoot;
            try
            {
                normalizedProjectRoot = Path.GetFullPath(projectRoot ?? string.Empty);
            }
            catch (Exception exception)
            {
                throw new InvalidOperationException("The projectile materializer requires a valid LUCKBOUND_F10_LINUX_PROJECT_ROOT.", exception);
            }

            string loadedProjectRoot = Path.GetFullPath(Directory.GetParent(Path.GetFullPath(Application.dataPath)).FullName);
            string route = Environment.GetEnvironmentVariable("LUCKBOUND_F10_LINUX_ROUTE");
            if (!string.Equals(normalizedProjectRoot, RequiredProjectRoot, StringComparison.Ordinal) ||
                !string.Equals(loadedProjectRoot, RequiredProjectRoot, StringComparison.Ordinal) ||
                !string.Equals(route, RequiredCiRoute, StringComparison.Ordinal))
                throw new InvalidOperationException("Projectile materialization is limited to the exact disposable V7 CI project and v7-projectile-input route.");

            return normalizedProjectRoot;
        }

        private static void ValidateAssetGuid(string metaFullPath)
        {
            string guid = AssetDatabase.AssetPathToGUID(PrefabPath);
            string metaGuid = File.ReadLines(metaFullPath)
                .Select(line => line.Trim())
                .Where(line => line.StartsWith("guid: ", StringComparison.Ordinal))
                .Select(line => line.Substring("guid: ".Length).Trim())
                .FirstOrDefault();

            if (!IsHexGuid(guid) || !string.Equals(guid, metaGuid, StringComparison.Ordinal) ||
                !string.Equals(AssetDatabase.GUIDToAssetPath(guid), PrefabPath, StringComparison.Ordinal))
                throw new InvalidDataException("The imported projectile GUID must match its persisted .meta sidecar.");
        }

        private static bool IsHexGuid(string value)
        {
            if (value == null || value.Length != 32) return false;
            return value.All(character =>
                (character >= '0' && character <= '9') ||
                (character >= 'a' && character <= 'f') ||
                (character >= 'A' && character <= 'F'));
        }

        private static string ProjectPath(string assetPath)
        {
            string projectRoot = Directory.GetParent(Application.dataPath).FullName;
            return Path.Combine(projectRoot, assetPath.Replace('/', Path.DirectorySeparatorChar));
        }
    }
}
