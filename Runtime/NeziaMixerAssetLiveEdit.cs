#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Nezia.Unity
{
    // (Editor 専用) 解決済みの Mixer を編集したときの反映。
    //
    // 作り直すと、鳴っている音や登録済みサウンドが古いバスを指したままになり、古いバスも残って上限に達する。
    // そのため作ってあるバスを使い続け、前回反映した内容と違うところだけを送る。
    public sealed partial class NeziaMixerAsset
    {
        /// <summary>ネイティブに反映済みの内容 (次の編集との差分を取るため)。</summary>
        private sealed class AppliedBus
        {
            public BusNode Node;
            public NeziaBus Parent; // Master 直下なら Invalid
            public float Gain;
            public bool Muted;
            public readonly List<AppliedEffect> Effects = new();
            public bool EffectsRemoved;
            public string ParametersJson; // つなぎ直しが必要なら null
        }

        private struct AppliedEffect
        {
            public BusEffect Spec; // 未設定の要素は null
            public NeziaEffectPosition Position;
            public string Json;
        }

        private struct AppliedSend
        {
            public string Source;
            public string TargetBus;
            public SendTargetKind Target;
            public int TargetEffectIndex;
            public NeziaSendPosition Position;
            public float Gain;
            public NeziaEffect Compressor; // sidechain の送り先。それ以外は Invalid
        }

        private readonly Dictionary<string, AppliedBus> _applied = new(StringComparer.Ordinal);
        private readonly List<AppliedSend> _appliedSends = new();
        // Mixer から消したバス。まだ使っている音があるかもしれないので破棄せず、Master につないで次に足すバスで使う。
        private readonly Stack<NeziaBus> _spareBuses = new();
        private bool _edited;
        private bool _rebuildSends;

        /// <summary>(テスト用) 最後にネイティブへ送ったエフェクトの設定。</summary>
        internal string AppliedEffectJson(string busName, int index) => _applied[busName].Effects[index].Json;

        private void ForgetLiveEdit()
        {
            _applied.Clear();
            _appliedSends.Clear();
            _spareBuses.Clear();
            _edited = false;
            _rebuildSends = false;
        }

        private bool TryReuseSpareBus(NeziaBus parent, float gain, out NeziaBus bus)
        {
            if (!_spareBuses.TryPeek(out bus)) return false;
            if (parent.IsValid) bus.SetOutput(parent); // すでに Master につないである
            bus.Gain = gain;
            _spareBuses.Pop();
            return true;
        }

        private void RecordBus(string busName, BusNode node, NeziaBus parent) => _applied[busName] = new AppliedBus
        {
            Node = node,
            Parent = parent,
            Gain = node.gain,
            Muted = node.muted,
        };

        private void RecordEffects(string busName, BusNode node)
        {
            var applied = _applied[busName];
            applied.Effects.Clear();
            applied.EffectsRemoved = false;
            if (node.effects == null) return;
            foreach (var spec in node.effects)
                applied.Effects.Add(new AppliedEffect
                {
                    Spec = spec,
                    Position = spec?.position ?? default,
                    Json = spec != null ? JsonUtility.ToJson(spec) : null,
                });
        }

        private void RecordSend(SendNode spec, NeziaEffect compressor) => _appliedSends.Add(new AppliedSend
        {
            Source = spec?.source,
            TargetBus = spec?.targetBus,
            Target = spec?.target ?? default,
            TargetEffectIndex = spec?.targetEffectIndex ?? 0,
            Position = spec?.position ?? default,
            Gain = spec?.gain ?? 0f,
            Compressor = compressor,
        });

        /// <summary>
        /// 編集した内容を、作ってあるバスに反映する。途中で例外になったら、次に呼ばれたときに続きから行う。
        /// </summary>
        private void ApplyEdits()
        {
            if (!_edited) return;

            FollowRenames();

            var removed = new List<string>();
            var effectsChanged = new List<string>();
            bool hadInvalid = false;
            foreach (var pair in _resolved)
            {
                if (!pair.Value.IsValid) { removed.Add(pair.Key); hadInvalid = true; }
                else if (!_byName.TryGetValue(pair.Key, out var node)) removed.Add(pair.Key);
                else if (EffectsNeedRebuild(_applied[pair.Key], node)) effectsChanged.Add(pair.Key);
            }
            if (removed.Count > 0 || effectsChanged.Count > 0)
            {
                // 空きができたかもしれないので、上限で飛ばしたエフェクトをもう一度試す。
                foreach (var pair in _resolvedEffects)
                    if (HasSkippedEffect(pair.Key, pair.Value)
                        && !removed.Contains(pair.Key) && !effectsChanged.Contains(pair.Key))
                        effectsChanged.Add(pair.Key);
            }

            // Send → エフェクト → バスの順に外す (送り先が先に消えないように)。
            if (_resolvedSends != null
                && (hadInvalid || removed.Count > 0 || effectsChanged.Count > 0 || SendsNeedRebuild()))
                RemoveSends();
            foreach (var busName in effectsChanged) RemoveEffects(busName);
            foreach (var busName in removed) RemoveEffects(busName);

            // 親の入れ替えの途中で循環しないよう、親が変わるバスをいったん Master につなぐ。
            var master = NeziaEngine.MasterBus;
            var reparented = new List<string>();
            foreach (var pair in _resolved)
            {
                if (removed.Contains(pair.Key) || !ParentChanged(pair.Key)) continue;
                reparented.Add(pair.Key);
                pair.Value.SetOutput(master);
                _applied[pair.Key].Parent = NeziaBus.Invalid;
            }

            foreach (var busName in removed)
            {
                var bus = _resolved[busName];
                UnbindParameters(busName);
                if (bus.IsValid)
                {
                    bus.SetOutput(master);
                    bus.Gain = 1f;
                    bus.Muted = false;
                    _spareBuses.Push(bus);
                }
                _resolved.Remove(busName);
                _applied.Remove(busName);
            }

            foreach (var busName in reparented)
            {
                var parentName = _byName[busName].parent;
                if (string.IsNullOrEmpty(parentName)) continue;
                var parent = ResolveInternal(parentName, new HashSet<string>(StringComparer.Ordinal));
                if (!parent.IsValid) continue;
                _resolved[busName].SetOutput(parent);
                _applied[busName].Parent = parent;
            }

            foreach (var pair in _resolved)
            {
                var bus = pair.Value;
                if (!bus.IsValid) continue;
                var node = _byName[pair.Key];
                var applied = _applied[pair.Key];
                applied.Node = node;
                if (applied.Gain != node.gain) { bus.Gain = node.gain; applied.Gain = node.gain; }
                if (applied.Muted != node.muted) { bus.Muted = node.muted; applied.Muted = node.muted; }
                bool rebuilt = applied.EffectsRemoved;
                if (rebuilt) BuildEffects(pair.Key, node, bus);
                else UpdateEffects(pair.Key, node, applied);
                if (rebuilt || applied.ParametersJson != ParametersJson(node)) BindParameters(pair.Key, node, bus);
            }

            if (_rebuildSends) EnsureSendsBuilt();
            else if (_resolvedSends != null) UpdateSends();
            _rebuildSends = false;
            _edited = false;
        }

        /// <summary>名前だけを変えたバスは、同じバスのまま新しい名前で引けるようにする。</summary>
        private void FollowRenames()
        {
            List<(string from, string to)> renames = null;
            foreach (var pair in _applied)
            {
                if (_byName.ContainsKey(pair.Key)) continue;
                var newName = pair.Value.Node.name;
                if (string.IsNullOrEmpty(newName) || _resolved.ContainsKey(newName)) continue;
                if (_byName.TryGetValue(newName, out var node) && ReferenceEquals(node, pair.Value.Node))
                    (renames ??= new()).Add((pair.Key, newName));
            }
            if (renames == null) return;
            foreach (var (from, to) in renames)
            {
                Move(_resolved, from, to);
                Move(_applied, from, to);
                Move(_resolvedEffects, from, to);
                Move(_bindings, from, to);
            }
        }

        private static void Move<T>(Dictionary<string, T> map, string from, string to)
        {
            if (map.Remove(from, out var value)) map[to] = value;
        }

        private bool ParentChanged(string busName)
        {
            var current = _applied[busName].Parent;
            var parentName = _byName[busName].parent;
            if (string.IsNullOrEmpty(parentName)) return current.IsValid;
            return !_resolved.TryGetValue(parentName, out var parent) || parent != current;
        }

        private static bool EffectsNeedRebuild(AppliedBus applied, BusNode node)
        {
            if (applied.EffectsRemoved) return true;
            int count = node.effects?.Count ?? 0;
            if (applied.Effects.Count != count) return true;
            for (int i = 0; i < count; i++)
            {
                var spec = node.effects[i];
                var a = applied.Effects[i];
                if (spec?.Kind != a.Spec?.Kind) return true;
                if (spec != null && spec.position != a.Position) return true;
            }
            return false;
        }

        private bool HasSkippedEffect(string busName, NeziaEffect[] effects)
        {
            var applied = _applied[busName].Effects;
            for (int i = 0; i < effects.Length && i < applied.Count; i++)
                if (!effects[i].IsValid && applied[i].Spec != null) return true;
            return false;
        }

        private void RemoveEffects(string busName)
        {
            if (_resolvedEffects.Remove(busName, out var effects))
                foreach (var fx in effects) fx.Remove();
            _applied[busName].EffectsRemoved = true;
        }

        /// <summary>種類も順番も同じなら、値だけを送る (残響などの状態を消さない)。</summary>
        private void UpdateEffects(string busName, BusNode node, AppliedBus applied)
        {
            if (!_resolvedEffects.TryGetValue(busName, out var effects)) return;
            for (int i = 0; i < effects.Length; i++)
            {
                var spec = node.effects[i];
                if (spec == null || !effects[i].IsValid) continue;
                var json = JsonUtility.ToJson(spec);
                var a = applied.Effects[i];
                if (json == a.Json) continue;
                spec.ApplyInitial(effects[i]);
                effects[i].Enabled = spec.enabled;
                a.Spec = spec;
                a.Json = json;
                applied.Effects[i] = a;
            }
        }

        private bool SendsNeedRebuild()
        {
            if (_appliedSends.Count != sends.Count) return true;
            for (int i = 0; i < sends.Count; i++)
            {
                var spec = sends[i];
                var a = _appliedSends[i];
                if (spec?.source != a.Source || spec?.targetBus != a.TargetBus) return true;
                if (spec != null && (spec.target != a.Target || spec.targetEffectIndex != a.TargetEffectIndex))
                    return true;
            }
            return false;
        }

        private void RemoveSends()
        {
            _rebuildSends = true;
            var old = _resolvedSends;
            _resolvedSends = null;
            for (int i = 0; i < old.Length; i++)
            {
                if (!old[i].IsValid) continue;
                try
                {
                    old[i].Remove();
                    // sidechain で動く設定のままだと、入力がなくなった Compressor が効かなくなる。
                    if (_appliedSends[i].Compressor.IsValid)
                        NeziaBus.BindCompressorSidechain(_appliedSends[i].Compressor, false);
                }
                catch (NeziaException e) when (e.Code == NeziaErrorCode.InvalidHandle)
                {
                    // スクリプトから外されていた。
                }
            }
        }

        private void UpdateSends()
        {
            for (int i = 0; i < _resolvedSends.Length; i++)
            {
                var spec = sends[i];
                var a = _appliedSends[i];
                var send = _resolvedSends[i];
                if (spec == null || !send.IsValid) continue;
                if (spec.gain != a.Gain) send.Gain = spec.gain;
                if (spec.position != a.Position) send.Position = spec.position;
                a.Gain = spec.gain;
                a.Position = spec.position;
                _appliedSends[i] = a;
            }
        }
    }
}
#endif
