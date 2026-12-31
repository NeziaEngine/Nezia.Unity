using System;
using System.Collections.Generic;
using Nezia.Unity.Editor.Macros;
using UnityEditor;
using UnityEngine.UIElements;

namespace Nezia.Unity.Editor.Mixer
{
    // 選択中のバスの Macros 欄。
    public sealed partial class NeziaMixerInspector
    {
        private NeziaMacroSection<NeziaMixerAsset.BusEffect> _macros;

        private void BuildMacrosSection(VisualElement parent)
            => parent.Add(_macros = new NeziaMacroSection<NeziaMixerAsset.BusEffect>(
                () => SelectedBus()?.effects,
                change =>
                {
                    var bus = SelectedBus();
                    if (bus == null) return;
                    Undo.RecordObject(Asset, "Edit Macro");
                    KeepSidechainTargets(bus, change);
                    ApplyEffectChange();
                }));

        private NeziaMixerAsset.BusNode SelectedBus()
        {
            var asset = Asset;
            if (asset == null || _selectedBusIndex < 0 || _selectedBusIndex >= asset.Buses.Count) return null;
            var bus = asset.Buses[_selectedBusIndex];
            if (bus != null) bus.effects ??= new List<NeziaMixerAsset.BusEffect>();
            return bus;
        }

        /// <summary>
        /// エフェクトの数や順番が変わっても、sidechain の Send が同じ Compressor を指すようにする
        /// (Send は送り先を番号で持つ)。
        /// </summary>
        private void KeepSidechainTargets(NeziaMixerAsset.BusNode bus, Action change)
        {
            var before = bus.effects.ToArray();
            change();
            foreach (var send in Asset.EditableSends)
            {
                if (send == null || send.target != NeziaMixerAsset.SendTargetKind.CompressorSidechain
                    || send.targetBus != bus.name || (uint)send.targetEffectIndex >= (uint)before.Length) continue;
                int now = bus.effects.IndexOf(before[send.targetEffectIndex]);
                if (now >= 0) send.targetEffectIndex = now;
            }
        }

        private static string MacroSuffix(NeziaMixerAsset.BusEffect effect) => effect.macro == null
            ? string.Empty
            : $" — {NeziaMacroLibrary.Find(effect.macro.name)?.Label ?? effect.macro.name}";
    }
}
