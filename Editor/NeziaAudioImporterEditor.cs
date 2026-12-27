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
                if (prop.propertyPath != "m_Script") root.Add(new PropertyField(prop));
            root.Add(new IMGUIContainer(ApplyRevertGUI));
            return root;
        }
    }
}
