using System;
using System.Collections.Generic;
using Nezia.Native;
using UnityEngine;

namespace Nezia.Unity
{
    // ゲームパラメータとバスのつなぎ。
    //
    // バスを作るときにつなぐ。バス・エフェクトを破棄するとネイティブ側で外れるので、破棄のためには外さない。
    // ゲームパラメータを登録し直したとき (範囲の変更など) は、バスごとにすべて外してつなぎ直す。
    public sealed partial class NeziaMixerAsset : INeziaRegisteredAsset
    {
        private readonly Dictionary<string, List<NeziaGameParamBindingId>> _bindings = new(StringComparer.Ordinal);

        private WeakReference<INeziaRegisteredAsset> _weakSelf;
        WeakReference<INeziaRegisteredAsset> INeziaRegisteredAsset.WeakSelf => _weakSelf ??= new(this);

        /// <summary>使っているゲームパラメータが登録し直されたので、つなぎ直す。</summary>
        void INeziaRegisteredAsset.InvalidateRegistration()
        {
            if (!NeziaEngine.IsInitialized) return;
#if UNITY_EDITOR
            if (_resolvedGeneration != NeziaEngine.Generation) return;
            if (_edited)
            {
                // 編集がまだ反映されていない。反映するときに、つなぎ直しも行わせる。
                foreach (var applied in _applied.Values) applied.ParametersJson = null;
                return;
            }
#endif
            if (_byName == null) return;
            foreach (var pair in _resolved)
                if (_byName.TryGetValue(pair.Key, out var node)) BindParameters(pair.Key, node, pair.Value);
        }

        /// <summary>バスの音量とエフェクトを、設定どおりにつなぐ。つなぎがあれば先に外す。</summary>
        private unsafe void BindParameters(string busName, BusNode node, NeziaBus bus)
        {
            UnbindParameters(busName);
#if UNITY_EDITOR
            _applied[busName].ParametersJson = ParametersJson(node);
#endif
            if (!bus.IsValid) return;
            var engine = NeziaEngine.RequireHandle();
            if (node.parameters != null)
                foreach (var p in node.parameters)
                {
                    if (p == null || !TryPrepare(
                            engine, p.parameter, NeziaParameterCurves.TargetVolume, p.curve, out var id, out var curve))
                        continue;
                    AddBinding(engine, busName, "Gain", curve, LibNezia.nezia_bus_bind_gain(engine, bus.Id, id, curve));
                }

            if (!_resolvedEffects.TryGetValue(busName, out var effects)) return;
            for (int i = 0; i < effects.Length && i < node.effects.Count; i++)
            {
                if (!effects[i].IsValid || node.effects[i]?.parameters == null) continue;
                foreach (var p in node.effects[i].parameters)
                {
                    if (p == null || !TryPrepare(
                            engine, p.parameter, NeziaParameterCurves.TargetEffectParam, p.curve, out var id, out var curve))
                        continue;
                    AddBinding(
                        engine, busName, $"エフェクト[{i}] ({effects[i].Kind})", curve,
                        LibNezia.nezia_effect_bind_param(engine, effects[i].Id, p.effectParameter, id, curve));
                }
            }
        }

        private unsafe bool TryPrepare(
            Nezia.Native.NeziaEngine* engine, NeziaGameParameter parameter, uint target, AnimationCurve curve,
            out NeziaGameParamId id, out NeziaGameParamCurveId curveId)
        {
            id = default;
            curveId = default;
            if (parameter == null) return false;
            parameter.Dependents.Add(this); // 失敗しても張る (直したときにつなぎ直すため)
            return parameter.TryGetNative(engine, out id)
                && NeziaParameterCurves.TryCreate(engine, parameter, target, curve, out curveId);
        }

        private unsafe void AddBinding(
            Nezia.Native.NeziaEngine* engine, string busName, string label,
            NeziaGameParamCurveId curve, NeziaGameParamBindingId binding)
        {
            // つなぎが使っている間は解放されない。
            LibNezia.nezia_game_param_curve_destroy(engine, curve);
            if (binding.index == uint.MaxValue)
            {
                Debug.LogWarning(
                    $"[NeziaMixerAsset:{name}] バス '{busName}' の {label} をゲームパラメータにつなげませんでした。" +
                    "同じ項目を 2 回つないでいないか、全体で 64 件を超えていないかを確認してください。", this);
                return;
            }
            if (!_bindings.TryGetValue(busName, out var list)) _bindings[busName] = list = new();
            list.Add(binding);
        }

        private unsafe void UnbindParameters(string busName)
        {
            if (!_bindings.Remove(busName, out var list)) return;
            // エフェクトと一緒に外れたものが混ざっていてもよい (無効な ID は無視される)。
            foreach (var id in list) LibNezia.nezia_game_param_unbind(NeziaEngine.RequireHandle(), id);
        }

#if UNITY_EDITOR
        [Serializable]
        private sealed class ParameterList
        {
            public List<NeziaBusParameter> gain;
            public List<NeziaEffectParameter> effect;
        }

        /// <summary>つなぎの設定の中身 (編集で変わったかを調べるため)。</summary>
        private static string ParametersJson(BusNode node)
        {
            var json = JsonUtility.ToJson(new ParameterList { gain = node.parameters });
            if (node.effects != null)
                foreach (var e in node.effects)
                    json += JsonUtility.ToJson(new ParameterList { effect = e?.parameters });
            return json;
        }

        private static void ValidateParameters(BusNode node, List<string> errors)
        {
            void Check(NeziaGameParameter p, string label)
            {
                if (p != null && p.Source != NeziaGameParameterSource.Game)
                    errors.Add($"バス '{node.name}' の {label} につないだ '{p.name}' は、音ごとに決まる値 ({p.Source}) なので、" +
                               "バスでは既定値のまま変わりません。");
            }
            if (node.parameters != null)
                foreach (var p in node.parameters) Check(p?.parameter, "Gain");
            if (node.effects == null) return;
            for (int i = 0; i < node.effects.Count; i++)
            {
                if (node.effects[i]?.parameters == null) continue;
                var used = new HashSet<byte>();
                foreach (var p in node.effects[i].parameters)
                {
                    if (p == null) continue;
                    Check(p.parameter, $"Effect[{i}]");
                    if (p.parameter != null && !used.Add(p.effectParameter))
                        errors.Add($"バス '{node.name}' の Effect[{i}] の同じ項目に、ゲームパラメータを 2 つつないでいます。");
                }
            }
        }
#endif
    }
}
