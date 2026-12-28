#if UNITY_EDITOR
using System;
using OmniBuf;
using UnityEditor;
using UnityEngine;

namespace OmniBuf.Unity.Editor
{
    /// <summary>
    /// Custom Inspector for <see cref="OmniBufAsset"/> showing packet size, embedded Field #0 schema metadata, and blind JSON preview.
    /// </summary>
    [CustomEditor(typeof(OmniBufAsset))]
    public sealed class OmniBufInspector : UnityEditor.Editor
    {
        private string _cachedJson;
        private string _cachedTypeName;
        private string _cachedError;
        private int _cachedLength = -1;

        public override void OnInspectorGUI()
        {
            OmniBufAsset asset = (OmniBufAsset)target;
            if (asset == null)
            {
                return;
            }

            if (_cachedLength != asset.ByteLength)
            {
                RefreshPreview(asset);
            }

            EditorGUILayout.LabelField("OmniBuf Binary Packet", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Wire Size", asset.ByteLength + " bytes");

            if (!string.IsNullOrEmpty(_cachedTypeName))
            {
                EditorGUILayout.LabelField("SchemaMeta Type", _cachedTypeName);
            }

            if (!string.IsNullOrEmpty(_cachedError))
            {
                EditorGUILayout.HelpBox(_cachedError, MessageType.Error);
                return;
            }

            EditorGUILayout.Space(4f);
            EditorGUILayout.LabelField("Schema-less Blind JSON Preview", EditorStyles.boldLabel);
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.TextArea(_cachedJson ?? "{}", GUILayout.MinHeight(120f));
            }

            if (GUILayout.Button("Copy Blind JSON"))
            {
                EditorGUIUtility.systemCopyBuffer = _cachedJson ?? "{}";
            }
        }

        private void RefreshPreview(OmniBufAsset asset)
        {
            _cachedLength = asset.ByteLength;
            _cachedError = null;
            _cachedTypeName = null;
            try
            {
                SchemaMeta meta = asset.ReadSchemaMeta();
                _cachedTypeName = meta != null ? meta.TypeName : "(none)";
                _cachedJson = asset.DecodeBlindJson(fallbackOnNonFinite: true);
            }
            catch (Exception ex)
            {
                _cachedJson = string.Empty;
                _cachedError = ex.Message;
            }
        }
    }
}
#endif
