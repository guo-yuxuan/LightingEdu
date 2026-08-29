using UnityEditor;
using UnityEngine;

namespace AIConfig.Editor
{
    [CustomEditor(typeof(AIModelCatalog))]
    public sealed class AIModelCatalogEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            EditorGUILayout.HelpBox(
                "这里统一管理项目使用的模型名称和 API 端点。" +
                "Prompt、结构、认证和任务行为仍由各自所属的配置负责。",
                MessageType.Info);

            DrawEndpoint("阶段 1 · 灯光方案分析", "lightingPlanAnalysis");
            DrawEndpoint("阶段 1 · 参考图生成", "lightingReferenceRender");
            DrawEndpoint("阶段 2 · 实时教学", "realtimeTutor");
            DrawModelOnly("阶段 2 · 输入转写", "inputTranscription");
            DrawEndpoint("记录 · 状态提取", "stateExtraction");
            DrawEndpoint("记录 · 教学图片分析", "lessonImageReview");
            DrawEndpoint("报告 · 课程分析", "lessonReportAnalysis");
            DrawEndpoint("强化训练 · 方案分析", "reinforcementPlanAnalysis");

            serializedObject.ApplyModifiedProperties();
        }

        private void DrawEndpoint(string title, string propertyName)
        {
            SerializedProperty group = serializedObject.FindProperty(propertyName);
            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
            EditorGUI.indentLevel++;
            EditorGUILayout.PropertyField(group.FindPropertyRelative("model"), new GUIContent("模型"));
            EditorGUILayout.PropertyField(group.FindPropertyRelative("endpoint"), new GUIContent("端点"));
            EditorGUI.indentLevel--;
        }

        private void DrawModelOnly(string title, string propertyName)
        {
            SerializedProperty group = serializedObject.FindProperty(propertyName);
            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
            EditorGUI.indentLevel++;
            EditorGUILayout.PropertyField(group.FindPropertyRelative("model"), new GUIContent("模型"));
            EditorGUI.indentLevel--;
        }
    }
}
