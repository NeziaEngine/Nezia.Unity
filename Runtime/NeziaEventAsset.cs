using System;
using System.Collections.Generic;
using Nezia.Native;
using UnityEngine;
using Object = UnityEngine.Object;
using NeziaEventActionNative = Nezia.Native.NeziaEventAction;

namespace Nezia.Unity
{
    /// <summary>Event のアクションの種類 (値は FFI の <c>NEZIA_EVENT_ACTION_*</c> と同じ)。</summary>
    public enum NeziaEventActionType : byte
    {
        /// <summary>サウンドを鳴らす。</summary>
        Play = 0,
        /// <summary>止める (サウンド未指定ならすべて)。</summary>
        Stop = 1,
        /// <summary>一時停止する (サウンド未指定ならすべて)。</summary>
        Pause = 2,
        /// <summary>再開する (サウンド未指定ならすべて)。</summary>
        Resume = 3,
        /// <summary>再生位置を移す。</summary>
        Seek = 4,
        /// <summary>Snapshot を適用する (常に全体に効く)。</summary>
        ApplySnapshot = 5,
        /// <summary><see cref="NeziaEngine.UserNotified"/> でゲームに知らせる。</summary>
        Notify = 6,
        /// <summary>別の Event を呼ぶ (4 段まで)。</summary>
        PostEvent = 7,
    }

    /// <summary><c>Stop</c> / <c>Pause</c> / <c>Resume</c> が効く範囲。</summary>
    public enum NeziaActionScope : byte
    {
        /// <summary>Event を呼んだ GameObject で、Event から鳴らした音。</summary>
        GameObject = 0,
        /// <summary>すべての音。</summary>
        Global = 1,
    }

    /// <summary>Event のアクション 1 件。使うフィールドは <see cref="type"/> で決まる。</summary>
    [Serializable]
    public sealed class NeziaEventAction
    {
        [Tooltip("アクションの種類。")]
        public NeziaEventActionType type;

        [Tooltip("対象のサウンド。Stop / Pause / Resume で空にすると、範囲内のすべてのサウンドが対象。")]
        public NeziaSoundAsset sound;

        [Tooltip("効く範囲。GameObject = Event を呼んだ GameObject / Global = 全体。")]
        public NeziaActionScope scope;

        [Tooltip("適用する Snapshot。")]
        public NeziaSnapshotAsset snapshot;

        [Tooltip("呼ぶ Event。循環は登録できない。")]
        public NeziaEventAsset eventAsset;

        [Tooltip("NeziaEngine.UserNotified に渡る値。")]
        public uint tag;

        [Min(0f), Tooltip("再生位置 (秒)。")]
        public float position;

        [Min(0f), Tooltip("フェードの長さ (秒)。")]
        public float fade;

        [Min(0f), Tooltip("PostEvent を呼んでから実行するまでの遅延 (秒)。Play / Stop はサンプル単位で正確。")]
        public float delay;
    }

    /// <summary>
    /// Event: ゲームから呼ぶアクションのリスト。
    /// <see cref="NeziaEngine.PostEvent(NeziaEventAsset, GameObject)"/> で呼ぶ。
    ///
    /// <para>
    /// アクションは並び順に実行される。ゲームのコードは「何が起きたか」(<c>Player_Jump</c> など) だけを
    /// 呼び、どの音を鳴らすか・止めるか・ミックスをどう変えるかはこのアセットが決める。
    /// </para>
    /// </summary>
    [CreateAssetMenu(menuName = "Nezia/Event", fileName = "NeziaEvent")]
    public sealed class NeziaEventAsset : ScriptableObject, INeziaNamedAsset, INeziaRegisteredAsset
    {
        [SerializeField, Tooltip("名前で呼ぶときの名前。空ならアセット名。大文字小文字は区別しない。")]
        private string _logicalName;

        [SerializeField, Tooltip("上から順に実行するアクション。")]
        private List<NeziaEventAction> _actions = new();

        private bool _registered;
        private bool _registering;
        private int _registeredGeneration;
        private NeziaEventId _id;
        private readonly EventHandles _handles = new();
        // このアセットを参照している、登録済みの Event。
        private readonly NeziaDependents _dependents = new();

        private sealed class EventHandles : NeziaAssetHandles
        {
            internal NeziaEventId? Id;

            internal override unsafe void Release()
            {
                if (Id is { } id) LibNezia.nezia_event_unregister(NeziaEngine.RequireHandle(), id);
                Id = null;
            }
        }

        /// <summary>
        /// 名前で呼ぶときの名前。未設定ならアセット名。null か空を設定するとアセット名に戻る。
        /// </summary>
        public string LogicalName
        {
            get => string.IsNullOrEmpty(_logicalName) ? name : _logicalName;
            set
            {
                _logicalName = value;
                InvalidateRegistration();
            }
        }

        bool INeziaNamedAsset.HasExplicitLogicalName => !string.IsNullOrEmpty(_logicalName);
        uint? INeziaNamedAsset.PendingNameKey { get; set; }
        unsafe void INeziaNamedAsset.RegisterNative() => TryGetEvent(NeziaEngine.RequireHandle(), out _);

        /// <summary>アクションの読み取り専用ビュー。</summary>
        public IReadOnlyList<NeziaEventAction> Actions => _actions;

        /// <summary>アクションを差し替える (実行時に Event を組み立てる場合)。実行中の再生には影響しない。</summary>
        public void SetActions(IEnumerable<NeziaEventAction> actions)
        {
            if (actions == null) throw new ArgumentNullException(nameof(actions));
            _actions = new List<NeziaEventAction>(actions);
            InvalidateRegistration();
        }

        internal NeziaDependents Dependents => _dependents;

        /// <summary>
        /// 最初の <see cref="NeziaEngine.PostEvent(NeziaEventAsset, GameObject)"/> でゲームが止まらないように、
        /// アクションで使う音声 (入れ子の Event の分も) を先に読み込んでおく。
        /// 動作と戻り値は <see cref="NeziaSoundAsset.LoadAsync"/> と同じ。
        /// </summary>
        public Awaitable<bool> LoadAsync()
        {
            var clips = new List<NeziaAudioClip>();
            CollectClips(new HashSet<Object>(), clips);
            return FinishLoading(NeziaLoad.Begin(clips));
        }

        private async Awaitable<bool> FinishLoading(List<Awaitable<NeziaBuffer>> loads)
        {
            bool ok = await NeziaLoad.WhenAll(loads);
            if (this == null) throw new OperationCanceledException();
            return Register() && ok;
        }

        private unsafe bool Register() => TryGetEvent(NeziaEngine.RequireHandle(), out _);

        // 種類によらず、登録するときに読むものと同じ範囲を集める (TryToNative)。
        private void CollectClips(HashSet<Object> seen, List<NeziaAudioClip> clips)
        {
            if (_actions == null || !seen.Add(this)) return;
            foreach (var a in _actions)
            {
                switch (a?.type)
                {
                    case NeziaEventActionType.Play:
                    case NeziaEventActionType.Stop:
                    case NeziaEventActionType.Pause:
                    case NeziaEventActionType.Resume:
                    case NeziaEventActionType.Seek:
                        if (a.sound != null) a.sound.CollectClips(seen, clips);
                        break;
                    case NeziaEventActionType.PostEvent:
                        if (a.eventAsset != null) a.eventAsset.CollectClips(seen, clips);
                        break;
                }
            }
        }

        /// <summary>登録済みの Event を返す (未登録なら登録する)。失敗時は <c>false</c>。</summary>
        internal unsafe bool TryGetEvent(Nezia.Native.NeziaEngine* engine, out NeziaEventId id)
        {
            // 世代不一致 = 旧エンジンに登録した ID。旧エンジンは free 済みなので解除は呼ばない。
            if (_registered && _registeredGeneration != NeziaEngine.Generation) Forget();
            if (!_registered)
            {
                if (_registering)
                {
                    Debug.LogWarning($"[Nezia] {name}: Event が自分自身を (間接的に) 呼んでいます。", this);
                    id = default;
                    return false;
                }
                _registering = true;
                try { _registered = Register(engine); }
                finally { _registering = false; }
            }
            id = _id;
            return _registered;
        }

        private unsafe bool Register(Nezia.Native.NeziaEngine* engine)
        {
            int count = _actions?.Count ?? 0;
            var native = new NeziaEventActionNative[count];
            int n = 0;
            for (int i = 0; i < count; i++)
            {
                if (_actions[i] == null) continue;
                if (TryToNative(engine, _actions[i], out native[n])) n++;
                else Debug.LogWarning(
                    $"[Nezia] {name}: アクション {i} ({_actions[i].type}) の対象が未設定または無効なため、飛ばします。", this);
            }
            fixed (NeziaEventActionNative* p = native)
            {
                _id = LibNezia.nezia_event_register(engine, p, (nuint)n);
            }
            if (_id.index == uint.MaxValue)
            {
                Debug.LogWarning(
                    $"[Nezia] {name}: Event を登録できませんでした " +
                    "(時間が負、または PostEvent の入れ子が 4 段を超えています)。", this);
                return false;
            }
            _registeredGeneration = NeziaEngine.Generation;
            _handles.Id = _id;
            NeziaAssetWatch.Watch(this, _handles);
            NeziaNames.OnRegistered(engine, this, NeziaNames.KindEvent, _id.index, _id.generation);
            return true;
        }

        private unsafe bool TryToNative(
            Nezia.Native.NeziaEngine* engine, NeziaEventAction a, out NeziaEventActionNative native)
        {
            native = new NeziaEventActionNative
            {
                kind = (byte)a.type,
                scope = (byte)a.scope,
                tag = a.tag,
                sound = NeziaSoundAsset.InvalidSoundId,
                snapshot = NeziaSnapshot.Invalid.Id,
                @event = new NeziaEventId { index = uint.MaxValue, generation = 0 },
                delay = a.delay,
                fade = a.fade,
                position = a.position,
            };
            switch (a.type)
            {
                case NeziaEventActionType.Play:
                case NeziaEventActionType.Seek:
                    if (a.sound == null) return false;
                    return TryResolveSound(engine, a.sound, out native.sound);
                case NeziaEventActionType.Stop:
                case NeziaEventActionType.Pause:
                case NeziaEventActionType.Resume:
                    if (a.sound == null) return true; // すべてのサウンド
                    native.has_sound = 1;
                    return TryResolveSound(engine, a.sound, out native.sound);
                case NeziaEventActionType.ApplySnapshot:
                    if (a.snapshot == null) return false;
                    a.snapshot.Dependents.Add(this);
                    if (!a.snapshot.TryGetNative(out var snapshot)) return false;
                    native.snapshot = snapshot.Id;
                    return true;
                case NeziaEventActionType.PostEvent:
                    if (a.eventAsset == null) return false;
                    a.eventAsset._dependents.Add(this);
                    return a.eventAsset.TryGetEvent(engine, out native.@event);
                default:
                    return a.type == NeziaEventActionType.Notify;
            }
        }

        // 失敗しても依存は張る (サウンド側を直したときに、この Event を登録し直すため)。
        private unsafe bool TryResolveSound(
            Nezia.Native.NeziaEngine* engine, NeziaSoundAsset sound, out NeziaSoundId id)
        {
            sound.Dependents.Add(this);
            return sound.TryGetSounds(engine, out id, out _);
        }

        /// <summary>
        /// 登録を解除する (実行中の再生には影響しない)。次に呼ばれたときに登録し直す。
        /// アクションや参照先のアセットが変わったときに呼ぶ。
        /// </summary>
        internal unsafe void InvalidateRegistration()
        {
            if (_registering) return; // 自分を (間接的に) 参照する Event の登録中
            _dependents.InvalidateAll();
            if (_registered && NeziaEngine.IsInitialized && _registeredGeneration == NeziaEngine.Generation)
                LibNezia.nezia_event_unregister(NeziaEngine.RequireHandle(), _id);
            Forget();
        }

        void INeziaRegisteredAsset.InvalidateRegistration() => InvalidateRegistration();

        private WeakReference<INeziaRegisteredAsset> _weakSelf;
        WeakReference<INeziaRegisteredAsset> INeziaRegisteredAsset.WeakSelf => _weakSelf ??= new(this);

        private void Forget()
        {
            _registered = false;
            _handles.Id = null;
            _id = new NeziaEventId { index = uint.MaxValue, generation = 0 };
            NeziaNames.Add(this);
        }

        private void OnValidate() => InvalidateRegistration();

        private void OnEnable() => Forget();

        private void OnDisable()
        {
            InvalidateRegistration();
            NeziaNames.Remove(this);
        }
    }
}
