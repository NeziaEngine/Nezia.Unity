using System;
using System.Collections.Generic;
using Nezia.Native;
using UnityEngine;

namespace Nezia.Unity
{
    /// <summary>
    /// 「床の材質」「昼 / 夜」のような、鳴らす音を選ぶための値の一覧。Wwise の Switch と State を兼ねる。
    ///
    /// <para>
    /// 今の値は全体で 1 つで、GameObject ごとに上書きできる (<see cref="NeziaEngine.SetSwitch"/>)。
    /// 値は <see cref="NeziaSwitchContainer"/> が再生の時点で読む。
    /// </para>
    /// </summary>
    [CreateAssetMenu(menuName = "Nezia/Switch Group", fileName = "NeziaSwitchGroup")]
    public sealed class NeziaSwitchGroup : ScriptableObject
    {
        [SerializeField, Tooltip("値の名前。いちばん上が初期値。大文字小文字は区別しない。")]
        private List<string> _values = new();

        // 登録済みの Group。今の値はネイティブにあるので、シーンを切り替えて参照が無くなっても
        // Unity に解放されないように、エンジンが動いている間は参照を持ち続ける。
        // Group を使う Container は道連れにしない (Dependents は弱参照)。
        private static readonly HashSet<NeziaSwitchGroup> s_registered = new();

        private NeziaSwitchGroupId _id;
        private readonly GroupHandles _handles = new();

        private sealed class GroupHandles : NeziaAssetHandles
        {
            internal NeziaSwitchGroupId? Id;

            internal override unsafe void Release()
            {
                s_registered.RemoveWhere(g => g == null);
                if (Id is { } id) LibNezia.nezia_switch_group_unregister(NeziaEngine.RequireHandle(), id);
                Id = null;
            }
        }

        private int _registeredGeneration; // 0 = 未登録
        private string _current;

        /// <summary>値の名前の読み取り専用ビュー。</summary>
        public IReadOnlyList<string> Values => _values;

        /// <summary>この Group を使っている Container (値の一覧が変わったら登録し直させる)。</summary>
        internal NeziaDependents Dependents { get; } = new();

        /// <summary>値の一覧を差し替える (実行時に組み立てる場合)。</summary>
        public void SetValues(IEnumerable<string> values)
        {
            if (values == null) throw new ArgumentNullException(nameof(values));
            _values = new List<string>(values);
            OnValidate();
        }

        /// <summary>値の名前に対応する番号 (一覧の位置)。</summary>
        internal bool TryGetValue(string valueName, out ushort value)
        {
            int n = Mathf.Min(_values?.Count ?? 0, ushort.MaxValue + 1);
            for (int i = 0; i < n; i++)
            {
                if (string.IsNullOrEmpty(valueName)
                    || !string.Equals(_values[i], valueName, StringComparison.OrdinalIgnoreCase)) continue;
                value = (ushort)i;
                return true;
            }
            value = 0;
            return false;
        }

        /// <summary>登録済みの Group を返す (未登録なら登録する)。</summary>
        internal unsafe bool TryGetNative(Nezia.Native.NeziaEngine* engine, out NeziaSwitchGroupId id)
        {
            if (_registeredGeneration != NeziaEngine.Generation)
            {
                _id = LibNezia.nezia_switch_group_register(engine, 0);
                if (_id.index == uint.MaxValue)
                {
                    Debug.LogWarning($"[Nezia] {name}: Switch Group を登録できませんでした。", this);
                    id = _id;
                    return false;
                }
                _registeredGeneration = NeziaEngine.Generation;
                _current = null;
                s_registered.Add(this);
                _handles.Id = _id;
                NeziaAssetWatch.Watch(this, _handles);
            }
            id = _id;
            return true;
        }

        /// <summary>全体の値を変える。</summary>
        internal unsafe bool SetGlobal(Nezia.Native.NeziaEngine* engine, string valueName, ushort value)
        {
            if (!TryGetNative(engine, out var id)) return false;
            _current = valueName;
            return LibNezia.nezia_switch_set(engine, id, value) == NeziaResult.Ok;
        }

        internal static void OnEngineShutdown() => s_registered.Clear();

        private bool IsRegistered => NeziaEngine.IsInitialized && _registeredGeneration == NeziaEngine.Generation;

        // 値の番号が変わりうるので、使っている Container を登録し直させ、全体の値も入れ直す。
        private unsafe void OnValidate()
        {
            Dependents.InvalidateAll();
            if (!IsRegistered) return;
            TryGetValue(_current, out var value); // 無くなっていれば初期値
            LibNezia.nezia_switch_set(NeziaEngine.RequireHandle(), _id, value);
        }

        // Domain Reload 後はネイティブハンドルは無効。
        private void OnEnable()
        {
            _registeredGeneration = 0;
            _handles.Id = null;
        }

        private unsafe void OnDisable()
        {
            Dependents.InvalidateAll();
            if (IsRegistered) LibNezia.nezia_switch_group_unregister(NeziaEngine.RequireHandle(), _id);
            _registeredGeneration = 0;
            _handles.Id = null;
            s_registered.Remove(this);
        }
    }
}
