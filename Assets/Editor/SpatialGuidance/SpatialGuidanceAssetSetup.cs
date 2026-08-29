using System;
using System.IO;
using LightingTutor;
using SpatialGuidance.Camera;
using SpatialGuidance.Debugging;
using SpatialGuidance.Placement;
using SpatialGuidance.UI;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SpatialGuidance.Editor
{
    /// <summary>Creates the documented prefab and applies non-destructive scene wiring.</summary>
    public static class SpatialGuidanceAssetSetup
    {
        private const string ScenePath = "Assets/Scenes/lightedu.unity";
        private const string PrefabFolder = "Assets/Prefabs/SpatialGuidance";
        private const string PrefabPath = PrefabFolder + "/LightPlacementGuidance.prefab";
        private const string FontSourcePath = "Assets/方正悠黑_508R.ttf";

        [MenuItem("Tools/Spatial Guidance/Configure MVP Assets")]
        public static void ConfigureMvpAssets()
        {
            EnsureFolder("Assets/Prefabs");
            EnsureFolder(PrefabFolder);

            Font uiFont = EnsureChineseFontSource();
            GameObject prefab = EnsureGuidancePrefab();
            AssignFontToPrefab(prefab, uiFont);

            Scene scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            LightingTutorService tutor = UnityEngine.Object.FindAnyObjectByType<LightingTutorService>(FindObjectsInactive.Include);
            if (tutor == null)
                throw new InvalidOperationException("LightingTutorService was not found in " + ScenePath);

            GameObject host = tutor.gameObject;
            LightPlacementGuidanceManager manager = GetOrAdd<LightPlacementGuidanceManager>(host);
            GetOrAdd<GuidanceCaptureContextStore>(host);
            GetOrAdd<PlacementPositionResolver>(host);
            GetOrAdd<PlacementAdjustmentController>(host);
            LightPlacementDebugPanel debugPanel = GetOrAdd<LightPlacementDebugPanel>(host);

            SerializedObject managerSo = new SerializedObject(manager);
            managerSo.FindProperty("_guidancePrefab").objectReferenceValue =
                prefab.GetComponent<LightPlacementGuidanceView>();
            managerSo.ApplyModifiedPropertiesWithoutUndo();

            SerializedObject tutorSo = new SerializedObject(tutor);
            tutorSo.FindProperty("_placementGuidanceManager").objectReferenceValue = manager;
            tutorSo.ApplyModifiedPropertiesWithoutUndo();

            SerializedObject debugSo = new SerializedObject(debugPanel);
            debugSo.FindProperty("_manager").objectReferenceValue = manager;
            debugSo.ApplyModifiedPropertiesWithoutUndo();

            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            AssetDatabase.SaveAssets();
            UnityEngine.Debug.Log($"[SpatialGuidanceSetup] Configured {PrefabPath} and {ScenePath}.");
        }

        [MenuItem("Tools/Spatial Guidance/Refresh Guidance Appearance")]
        public static void RefreshGuidanceAppearance()
        {
            EnsureFolder("Assets/Prefabs");
            EnsureFolder(PrefabFolder);
            Font uiFont = EnsureChineseFontSource();
            GameObject prefab = EnsureGuidancePrefab();
            AssignFontToPrefab(prefab, uiFont);
            AssetDatabase.SaveAssets();
            UnityEngine.Debug.Log($"[SpatialGuidanceSetup] Applied Chinese font to {PrefabPath}.");
        }

        private static GameObject EnsureGuidancePrefab()
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            if (prefab != null)
                return prefab;

            GameObject root = new GameObject("LightPlacementGuidance");
            root.AddComponent<LightPlacementGuidanceView>();
            prefab = PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
            UnityEngine.Object.DestroyImmediate(root);
            return prefab;
        }

        private static Font EnsureChineseFontSource()
        {
            Font sourceFont = AssetDatabase.LoadAssetAtPath<Font>(FontSourcePath);
            if (sourceFont == null)
                throw new FileNotFoundException("Chinese font source was not found.", FontSourcePath);
            return sourceFont;
        }

        private static void AssignFontToPrefab(GameObject prefab, Font fontSource)
        {
            LightPlacementGuidanceView view = prefab.GetComponent<LightPlacementGuidanceView>();
            if (view == null)
                throw new InvalidOperationException("LightPlacementGuidanceView is missing from " + PrefabPath);

            SerializedObject viewSo = new SerializedObject(view);
            SerializedProperty fontProperty = viewSo.FindProperty("_uiFontSource");
            if (fontProperty == null)
                throw new MissingFieldException(typeof(LightPlacementGuidanceView).FullName, "_uiFontSource");
            fontProperty.objectReferenceValue = fontSource;
            viewSo.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(view);
            PrefabUtility.SavePrefabAsset(prefab);
        }

        private static T GetOrAdd<T>(GameObject gameObject) where T : Component
        {
            return gameObject.GetComponent<T>() ?? gameObject.AddComponent<T>();
        }

        private static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path))
                return;

            string parent = Path.GetDirectoryName(path)?.Replace('\\', '/');
            string name = Path.GetFileName(path);
            if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(name))
                throw new InvalidOperationException("Invalid asset folder path: " + path);
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, name);
        }
    }
}
