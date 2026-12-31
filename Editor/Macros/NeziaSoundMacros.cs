using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace Nezia.Unity.Editor.Macros
{
    /// <summary>
    /// サウンドの Macros 欄。音声ファイルでは import の設定 (<see cref="NeziaAudioImporter"/>) を編集する。
    /// 強さは固定だけ: ゲームの値でこもらせるのは、Parameters の Low Pass と同じ。
    /// </summary>
    internal static class NeziaSoundMacros
    {
        internal const string EffectsProperty = "_effects";

        /// <summary>エフェクトの項目の手前に置く欄。複数選択では出さない。</summary>
        internal static VisualElement Create(SerializedObject so)
        {
            if (so.isEditingMultipleObjects) return new VisualElement();
            var section = new NeziaMacroSection<NeziaSoundAsset.SourceEffect>(
                () => EffectsOf(so.targetObject),
                change =>
                {
                    so.ApplyModifiedProperties();
                    Undo.RecordObject(so.targetObject, "Edit Macro");
                    change();
                    EditorUtility.SetDirty(so.targetObject);
                    so.Update();
                    // 直接書き換えると OnValidate が呼ばれないので、次の再生に反映させる。
                    if (so.targetObject is NeziaSoundAsset sound) sound.InvalidateRegistration();
                });
            section.TrackSerializedObjectValue(so, _ => section.RefreshIfChanged());
            return section;
        }

        private static List<NeziaSoundAsset.SourceEffect> EffectsOf(UnityEngine.Object target) => target switch
        {
            NeziaSoundAsset sound => sound.EditableEffects,
            NeziaAudioImporter importer => importer._effects,
            _ => null,
        };
    }
}
