using System.IO;
using Nezia.Unity.Editor.Macros;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace Nezia.Unity.Editor
{
    /// <summary>
    /// 音声ファイルの import 設定の Inspector。複数選択でまとめて編集でき、Apply で反映される。
    /// (エフェクトの一覧の描画が UI Toolkit なので、既定の IMGUI の描画は使わない。)
    /// </summary>
    [CustomEditor(typeof(NeziaAudioImporter)), CanEditMultipleObjects]
    internal sealed class NeziaAudioImporterEditor : ScriptedImporterEditor
    {
        public override VisualElement CreateInspectorGUI()
        {
            var root = new VisualElement();
            var prop = serializedObject.GetIterator();
            for (bool enter = true; prop.NextVisible(enter); enter = false)
            {
                if (prop.propertyPath == "m_Script") continue;
                if (prop.propertyPath == NeziaSoundMacros.EffectsProperty)
                    root.Add(NeziaSoundMacros.Create(serializedObject));
                root.Add(new PropertyField(prop));
            }
            var clip = targets.Length == 1
                ? AssetDatabase.LoadAssetAtPath<NeziaAudioClip>(((AssetImporter)target).assetPath)
                : null;
            if (clip != null) root.Add(new HelpBox(SizeText(clip), HelpBoxMessageType.Info));
            root.Add(new IMGUIContainer(ApplyRevertGUI));
            return root;
        }

        private string SizeText(NeziaAudioClip clip)
        {
            var file = new FileInfo(((AssetImporter)target).assetPath);
            var source = file.Exists ? EditorUtility.FormatBytes(file.Length) : "?";
            var stored = EditorUtility.FormatBytes(clip.Encoded.Length);
            if (clip.CompressedLayers == 0) return $"圧縮なし: {stored}。Project Settings > Nezia で圧縮できる。";
            var text = $"圧縮後: {stored} (元のファイル {source})";
            return clip.Length >= 60f
                ? text + "\n長い曲は、NeziaBuffer.LoadStreaming で鳴らすとメモリをほとんど使わない。"
                : text;
        }
    }
}
