using System;
using System.Collections.Generic;
using Nezia.Native;
using UnityEngine;

namespace Nezia.Unity
{
    /// <summary><see cref="NeziaGameParameter"/> の値をどこから取るか。</summary>
    public enum NeziaGameParameterSource : byte
    {
        /// <summary>ゲームが <see cref="NeziaEngine.SetParameter(NeziaGameParameter, float, GameObject)"/> で書く。</summary>
        [InspectorName("Game (SetParameter)")] Game = 0,
        /// <summary>リスナーまでの距離。3D の音だけで使える (2D の音とバスでは既定値になる)。</summary>
        [InspectorName("Distance (距離)")] Distance = 1,
        /// <summary>音源の正面とリスナーの方向のなす角 (0〜180 度)。3D の音だけで使える。</summary>
        [InspectorName("Direction (向き)")] Direction = 2,
    }

    /// <summary>
    /// 速度・体力・エンジン回転数のような <b>ゲームの値</b>。鳴っている音の音量・ピッチ・こもりと、
    /// バスの音量・エフェクトを連続的に動かす。Wwise の RTPC、FMOD の Parameter に当たる。
    ///
    /// <para>
    /// 値は <see cref="NeziaEngine.SetParameter(NeziaGameParameter, float, GameObject)"/> で書く。
    /// 全体の値が 1 つあり、GameObject ごとに上書きできる。値と音の関係 (カーブ) は、
    /// <see cref="NeziaSoundAsset"/> と <see cref="NeziaMixerAsset"/> の Parameters で設定する。
    /// </para>
    /// </summary>
    [CreateAssetMenu(menuName = "Nezia/Game Parameter", fileName = "NeziaGameParameter")]
    public sealed class NeziaGameParameter : ScriptableObject
    {
        [SerializeField, Tooltip(
            "NeziaEngine.SetParameter(\"名前\", 値) で使う名前。空ならアセット名。大文字小文字は区別しない。" +
            "サウンドや Event の名前とは別に扱う。")]
        internal string _logicalName;

        [SerializeField, Tooltip("値をどこから取るか。距離と向きは、エンジンが音ごとに求める (3D の音だけ)。")]
        private NeziaGameParameterSource _source;

        [SerializeField, Tooltip("値の範囲の下端。範囲の外の値は丸める。カーブの横軸の左端になる。")]
        private float _minValue;

        [SerializeField, Tooltip("値の範囲の上端。カーブの横軸の右端になる。")]
        private float _maxValue = 1f;

        [SerializeField, Tooltip("SetParameter を呼ぶまでの値。")]
        private float _defaultValue;

        [SerializeField, Min(0f), Tooltip("値が上がるとき、範囲の端から端まで動くのにかかる秒数。0 ですぐに変わる。")]
        private float _riseSeconds = 0.1f;

        [SerializeField, Min(0f), Tooltip("値が下がるとき、範囲の端から端まで動くのにかかる秒数。0 ですぐに変わる。")]
        private float _fallSeconds = 0.1f;

        /// <summary>名前で呼ぶときの名前。未設定ならアセット名。null か空を設定するとアセット名に戻る。</summary>
        public string LogicalName
        {
            get => string.IsNullOrEmpty(_logicalName) ? name : _logicalName;
            set
            {
                _logicalName = value;
                s_found.Clear();
            }
        }

        internal bool HasExplicitLogicalName => !string.IsNullOrEmpty(_logicalName);

        /// <summary>値をどこから取るか。</summary>
        public NeziaGameParameterSource Source => _source;
        /// <summary>値の範囲の下端。</summary>
        public float MinValue => _minValue;
        /// <summary>値の範囲の上端。</summary>
        public float MaxValue => _maxValue;
        /// <summary>書くまでの値。</summary>
        public float DefaultValue => _defaultValue;

        internal float RiseSeconds => _riseSeconds;
        internal float FallSeconds => _fallSeconds;

        /// <summary>定義をまとめて変える (実行時に組み立てる場合)。</summary>
        public void Configure(
            float minValue, float maxValue, float defaultValue,
            float riseSeconds = 0.1f, float fallSeconds = 0.1f,
            NeziaGameParameterSource source = NeziaGameParameterSource.Game)
        {
            _minValue = minValue;
            _maxValue = maxValue;
            _defaultValue = defaultValue;
            _riseSeconds = riseSeconds;
            _fallSeconds = fallSeconds;
            _source = source;
            OnValidate();
        }

        // ─── ネイティブ登録 ──────────────────────────────────────

        // 登録済みの値。全体の値はネイティブにあるので、シーンを切り替えて参照が無くなっても Unity に
        // 解放されないように、エンジンが動いている間は参照を持ち続ける (NeziaSwitchGroup と同じ)。
        private static readonly HashSet<NeziaGameParameter> s_registered = new();

        private sealed class ParameterHandles : NeziaAssetHandles
        {
            internal NeziaGameParamId? Id;

            internal override unsafe void Release()
            {
                s_registered.RemoveWhere(p => p == null);
                if (Id is { } id) LibNezia.nezia_game_param_unregister(NeziaEngine.RequireHandle(), id);
                Id = null;
            }
        }

        private readonly ParameterHandles _handles = new();
        private NeziaGameParamDef _registeredDef;
        private int _registeredGeneration; // 0 = 未登録
        private int _failedGeneration; // 登録に失敗した世代 (毎フレーム警告しない)
        private float? _globalValue;
        private bool _enabled;

        /// <summary>この値を使っているサウンドと Mixer (登録し直すと ID が変わるので、つなぎ直させる)。</summary>
        internal NeziaDependents Dependents { get; } = new();

        private NeziaGameParamDef ToNative() => new NeziaGameParamDef
        {
            min_value = _minValue,
            max_value = _maxValue,
            default_value = _defaultValue,
            rise_seconds = _riseSeconds,
            fall_seconds = _fallSeconds,
            source = (byte)_source,
        };

        private static bool SameDef(in NeziaGameParamDef a, in NeziaGameParamDef b)
            => a.min_value == b.min_value && a.max_value == b.max_value && a.default_value == b.default_value
               && a.rise_seconds == b.rise_seconds && a.fall_seconds == b.fall_seconds && a.source == b.source;

        private bool IsRegistered => NeziaEngine.IsInitialized && _registeredGeneration == NeziaEngine.Generation;

        /// <summary>登録済みの ID を返す (未登録なら登録する)。</summary>
        internal unsafe bool TryGetNative(Nezia.Native.NeziaEngine* engine, out NeziaGameParamId id)
        {
            if (_registeredGeneration != NeziaEngine.Generation)
            {
                _globalValue = null; // 前のエンジンの値は持ち越さない
                if (!_enabled || _failedGeneration == NeziaEngine.Generation || !Register(engine))
                {
                    id = new NeziaGameParamId { index = uint.MaxValue };
                    return false;
                }
            }
            id = _handles.Id.GetValueOrDefault();
            return true;
        }

        private unsafe bool Register(Nezia.Native.NeziaEngine* engine)
        {
            var def = ToNative();
            var id = LibNezia.nezia_game_param_register(engine, &def);
            // 外れたアセットが枠を使っているだけなら、片付けて登録し直す。
            if (id.index == uint.MaxValue && NeziaAssetWatch.ReleaseDestroyed())
                id = LibNezia.nezia_game_param_register(engine, &def);
            if (id.index == uint.MaxValue)
            {
                _failedGeneration = NeziaEngine.Generation;
                Debug.LogWarning(
                    $"[Nezia] {name}: ゲームパラメータを登録できませんでした。Min Value < Max Value か、数の上限 " +
                    "(NeziaSettings の Engine Config の Max Game Parameters) を確認してください。", this);
                return false;
            }
            _handles.Id = id;
            _registeredDef = def;
            _registeredGeneration = NeziaEngine.Generation;
            s_registered.Add(this);
            NeziaAssetWatch.Watch(this, _handles);
            return true;
        }

        private unsafe void Unregister()
        {
            if (IsRegistered && _handles.Id is { } id)
                LibNezia.nezia_game_param_unregister(NeziaEngine.RequireHandle(), id);
            _registeredGeneration = 0;
            _handles.Id = null;
            s_registered.Remove(this);
        }

        /// <summary>書ける値か。書けなければ警告する。</summary>
        internal bool CanSet(float value)
        {
            if (_source == NeziaGameParameterSource.Game && !float.IsNaN(value)) return true;
            Debug.LogWarning(
                float.IsNaN(value)
                    ? $"[Nezia] SetParameter: {name} に NaN は設定できません。"
                    : $"[Nezia] SetParameter: {name} の値はエンジンが求めるので ({_source})、設定できません。", this);
            return false;
        }

        /// <summary>全体の値を書く。</summary>
        internal unsafe bool SetGlobal(Nezia.Native.NeziaEngine* engine, float value)
        {
            if (!TryGetNative(engine, out var id)) return false;
            _globalValue = value;
            return LibNezia.nezia_game_param_set(engine, id, value) == NeziaResult.Ok;
        }

        internal static void OnEngineShutdown() => s_registered.Clear();

        // 定義はネイティブで変えられないので、登録し直して、書いた値とつなぎを移す。
        private unsafe void OnValidate()
        {
            s_found.Clear();
            _failedGeneration = 0;
            if (IsRegistered)
            {
                var def = ToNative();
                if (SameDef(def, _registeredDef)) return;
                var engine = NeziaEngine.RequireHandle();
                var global = _globalValue;
                Unregister();
                if (Register(engine) && global is { } v)
                    LibNezia.nezia_game_param_set(engine, _handles.Id.GetValueOrDefault(), v);
                NeziaGameObject.RewriteParameter(engine, this);
            }
            // 登録に失敗していた値を直したときも、使っている側をつなぎ直す。
            Dependents.InvalidateAll();
        }

        // ─── 名前 ────────────────────────────────────────────────
        //
        // GameObject の値はアセットごとに持つので、名前はここでアセットに直す (core の名前は使わない)。
        // 読み込み済みのアセットを弱参照で持ち、引いた結果を覚えておく。

        private static readonly List<WeakReference<NeziaGameParameter>> s_loaded = new();
        // 引いた結果。見つからなかった名前は null。読み込み・破棄・名前の変更で捨てる。
        private static readonly Dictionary<uint, WeakReference<NeziaGameParameter>> s_found = new();
        private bool _listed;

        /// <summary>読み込み済みのアセットを名前で引く。見つからない・重複しているときは 1 回だけ警告する。</summary>
        internal static bool TryFind(NeziaLogicalId id, string nameForLog, out NeziaGameParameter parameter)
        {
            parameter = null;
            if (s_found.TryGetValue(id.Value, out var weak))
            {
                if (weak == null) return false;
                if (weak.TryGetTarget(out parameter) && parameter != null) return true;
            }

            bool conflict = false;
            weak = null;
            parameter = null;
            s_loaded.RemoveAll(static w => !w.TryGetTarget(out var p) || p == null);
            foreach (var w in s_loaded)
            {
                if (!w.TryGetTarget(out var p) || NeziaLogicalId.FromName(p.LogicalName) != id) continue;
                if (parameter != null)
                {
                    // 明示した名前をアセット名より優先する。どちらも同じなら先に読み込んだ方。
                    if (p.HasExplicitLogicalName == parameter.HasExplicitLogicalName) conflict = true;
                    if (!p.HasExplicitLogicalName || parameter.HasExplicitLogicalName) continue;
                    conflict = false;
                }
                parameter = p;
                weak = w;
            }
            s_found[id.Value] = weak;
            if (parameter == null)
                Debug.LogWarning(
                    $"[Nezia] SetParameter: '{nameForLog ?? id.ToString()}' という名前のゲームパラメータが見つかりません " +
                    "(アセットが読み込まれているか、Logical Name を確認してください)。");
            else if (conflict)
                Debug.LogWarning(
                    $"[Nezia] 名前 '{nameForLog ?? id.ToString()}' を複数のゲームパラメータが使っています。" +
                    $"{parameter.name} を使います。Logical Name を変えてください。", parameter);
            return parameter != null;
        }

        private void OnEnable()
        {
            _enabled = true;
            // Domain Reload 後はネイティブハンドルは無効。
            _registeredGeneration = 0;
            _failedGeneration = 0;
            _handles.Id = null;
            s_found.Clear();
            if (_listed) return;
            _listed = true;
            s_loaded.Add(new WeakReference<NeziaGameParameter>(this));
        }

        private void OnDisable()
        {
            _enabled = false;
            _listed = false;
            s_loaded.RemoveAll(w => !w.TryGetTarget(out var p) || ReferenceEquals(p, this));
            s_found.Clear();
            Unregister();
            Dependents.InvalidateAll();
        }
    }
}
