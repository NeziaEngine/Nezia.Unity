using System;
using System.Collections.Generic;
using Nezia.Native;
using UnityEngine;

namespace Nezia.Unity
{
    /// <summary><see cref="NeziaSwitchContainer"/> の 1 件: Switch がこの値のときに鳴らすサウンド。</summary>
    [Serializable]
    public sealed class NeziaSwitchCase
    {
        [Tooltip("Switch Group の値の名前。")]
        public string value;

        [Tooltip("この値のときに鳴らすサウンド。Container も指定できる。")]
        public NeziaSoundAsset sound;
    }

    /// <summary>
    /// <see cref="NeziaSwitchGroup"/> の値で鳴らす子を選ぶ Container (床の材質で変わる足音など)。
    ///
    /// <para>
    /// 値は <see cref="NeziaEngine.SetSwitch"/> で変える。選ぶのは再生した時点で 1 回だけで、
    /// 鳴っている途中で値が変わっても切り替わらない。どれにも当てはまらなければ既定のサウンドを鳴らし、
    /// 既定も無ければ何も鳴らさない。
    /// </para>
    /// </summary>
    [CreateAssetMenu(menuName = "Nezia/Switch Container", fileName = "NeziaSwitchContainer")]
    public sealed class NeziaSwitchContainer : NeziaNestingContainer
    {
        [Header("Switch")]
        [SerializeField, Tooltip("この値で子を選ぶ。")]
        private NeziaSwitchGroup _group;

        [SerializeField, Tooltip("値ごとに鳴らすサウンド。")]
        private List<NeziaSwitchCase> _cases = new();

        [SerializeField, Tooltip("どの値にも当てはまらないときに鳴らすサウンド。空なら何も鳴らさない。")]
        private NeziaSoundAsset _defaultSound;

        /// <summary>子を選ぶのに使う Switch Group。</summary>
        public NeziaSwitchGroup Group => _group;

        /// <summary>値ごとのサウンドの読み取り専用ビュー。</summary>
        public IReadOnlyList<NeziaSwitchCase> Cases => _cases;

        /// <summary>どの値にも当てはまらないときのサウンド。</summary>
        public NeziaSoundAsset DefaultSound => _defaultSound;

        /// <summary>内容を差し替える (実行時に組み立てる場合)。鳴っている音には影響しない。</summary>
        public void SetCases(
            NeziaSwitchGroup group, IEnumerable<NeziaSwitchCase> cases, NeziaSoundAsset defaultSound = null)
        {
            if (cases == null) throw new ArgumentNullException(nameof(cases));
            _group = group;
            _cases = new List<NeziaSwitchCase>(cases);
            _defaultSound = defaultSound;
            InvalidateRegistration();
        }

        internal override int ChildCount => (_cases?.Count ?? 0) + 1;

        internal override NeziaSoundAsset ChildAt(int index)
            => index < ChildCount - 1 ? _cases[index]?.sound : _defaultSound;

        private protected override unsafe bool RegisterSounds(
            Nezia.Native.NeziaEngine* engine, List<NeziaSoundId> owned,
            out NeziaSoundId main, out NeziaSoundId raw)
        {
            main = raw = InvalidSoundId;
            if (_group == null)
            {
                Debug.LogWarning($"[Nezia] {name}: Switch Group が未設定です。", this);
                return false;
            }
            _group.Dependents.Add(this);
            if (!_group.TryGetNative(engine, out var group)) return false;

            var mains = new List<Native.NeziaSwitchCase>();
            var raws = new List<Native.NeziaSwitchCase>();
            var used = new HashSet<ushort>();
            for (int i = 0; i < (_cases?.Count ?? 0); i++)
            {
                var c = _cases[i];
                if (c == null) continue;
                if (!_group.TryGetValue(c.value, out var value))
                {
                    Debug.LogWarning(
                        $"[Nezia] {name}: 値 '{c.value}' は {_group.name} に無いため、飛ばします。", this);
                    continue;
                }
                if (!TryGetChild(engine, c.sound, $"値 '{c.value}'", out var m, out var r)) continue;
                if (!used.Add(value))
                {
                    Debug.LogWarning($"[Nezia] {name}: 値 '{c.value}' が 2 回以上あります。最初のものを使います。", this);
                    continue;
                }
                mains.Add(new Native.NeziaSwitchCase { value = value, sound = m });
                raws.Add(new Native.NeziaSwitchCase { value = value, sound = r });
            }

            NeziaSoundId defaultMain = InvalidSoundId, defaultRaw = InvalidSoundId;
            bool hasDefault = _defaultSound != null
                && TryGetChild(engine, _defaultSound, "既定", out defaultMain, out defaultRaw);
            main = Register(engine, group, mains, defaultMain, hasDefault);
            raw = Register(engine, group, raws, defaultRaw, hasDefault);
            return Own(owned, main, raw);
        }

        private static unsafe NeziaSoundId Register(
            Nezia.Native.NeziaEngine* engine, NeziaSwitchGroupId group,
            List<Native.NeziaSwitchCase> cases, NeziaSoundId defaultSound, bool hasDefault)
        {
            fixed (Native.NeziaSwitchCase* p = cases.ToArray())
            {
                return LibNezia.nezia_sound_register_switch(
                    engine, group, p, (nuint)cases.Count, defaultSound, hasDefault ? (byte)1 : (byte)0);
            }
        }
    }
}
