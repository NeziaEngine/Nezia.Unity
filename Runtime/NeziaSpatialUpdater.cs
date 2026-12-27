using System;
using Nezia.Native;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Jobs;

namespace Nezia.Unity
{
    /// <summary>姿勢を毎フレーム送るコンポーネント。</summary>
    internal interface INeziaSpatialOwner
    {
        /// <summary>表の詰め直しで自分の位置が変わった。</summary>
        void NotifySpatialIndexChanged(int newIndex);
    }

    /// <summary>
    /// 再生中の <see cref="NeziaAudioSource"/> (3D) と <see cref="NeziaGameObject"/> のエミッター姿勢 (位置・速度・向き) を
    /// TransformAccessArray + Burst Job でまとめて集め、1 フレームに 1 回の FFI
    /// (<c>nezia_emitter_batch_set_transforms</c>) でネイティブの共有状態へ書く。
    /// </summary>
    internal static class NeziaSpatialUpdater
    {
        internal struct EntryData
        {
            public NeziaEmitterId emitter;
            public Vector3 prevPos;
            public int hasPrev; // 0 = 初回未取得 / 1 = prevPos が有効
        }

        private static TransformAccessArray s_transforms;
        private static INeziaSpatialOwner[] s_owners = Array.Empty<INeziaSpatialOwner>();
        private static NativeArray<EntryData> s_entries;
        private static NativeArray<NeziaEmitterTransform> s_out;
        private static int s_count;
        private static int s_capacity;

        private const int InitialCapacity = 64;

        private static void EnsureCreated()
        {
            if (s_transforms.isCreated) return;
            s_transforms = new TransformAccessArray(InitialCapacity);
            s_owners = new INeziaSpatialOwner[InitialCapacity];
            s_entries = new NativeArray<EntryData>(InitialCapacity, Allocator.Persistent);
            s_out = new NativeArray<NeziaEmitterTransform>(InitialCapacity, Allocator.Persistent);
            s_capacity = InitialCapacity;
        }

        internal static int Register(INeziaSpatialOwner src, Transform t, NeziaEmitterId emitter)
        {
            EnsureCreated();
            if (s_count == s_capacity) Grow(s_capacity * 2);
            int idx = s_count++;
            s_transforms.Add(t);
            s_owners[idx] = src;
            s_entries[idx] = new EntryData
            {
                emitter = emitter,
                prevPos = t.position,
                hasPrev = 0,
            };
            return idx;
        }

        /// <summary>今の姿勢を 1 回だけ書く (再生の直前の初期位置用。速度は 0)。</summary>
        internal static unsafe void WriteNow(
            Nezia.Native.NeziaEngine* engine, NeziaEmitterId emitter, Transform transform)
        {
            var p = transform.position;
            var f = transform.forward;
            var t = new NeziaEmitterTransform
            {
                emitter = emitter,
                position = new NeziaVec3 { x = p.x, y = p.y, z = p.z },
                velocity = new NeziaVec3 { x = 0f, y = 0f, z = 0f },
                forward = new NeziaVec3 { x = f.x, y = f.y, z = f.z },
            };
            LibNezia.nezia_emitter_batch_set_transforms(engine, &t, 1);
        }

        internal static void Unregister(int idx)
        {
            if (idx < 0 || idx >= s_count) return;
            int last = s_count - 1;
            s_transforms.RemoveAtSwapBack(idx);
            if (idx != last)
            {
                var moved = s_owners[last];
                s_owners[idx] = moved;
                s_entries[idx] = s_entries[last];
                if (moved != null) moved.NotifySpatialIndexChanged(idx);
            }
            s_owners[last] = null;
            s_count = last;
        }

        private static void Grow(int newCap)
        {
            Array.Resize(ref s_owners, newCap);

            var newEntries = new NativeArray<EntryData>(newCap, Allocator.Persistent);
            NativeArray<EntryData>.Copy(s_entries, newEntries, s_count);
            s_entries.Dispose();
            s_entries = newEntries;

            s_out.Dispose();
            s_out = new NativeArray<NeziaEmitterTransform>(newCap, Allocator.Persistent);

            s_capacity = newCap;
        }

        internal static unsafe void Flush()
        {
            if (s_count == 0) return;
            if (!NeziaEngine.IsInitialized) return;

            var job = new GatherJob
            {
                entries = s_entries,
                output = s_out,
                dt = Time.deltaTime,
            };
            job.Schedule(s_transforms).Complete();

            var engine = NeziaEngine.RequireHandle();
            var ptr = (NeziaEmitterTransform*)NativeArrayUnsafeUtility.GetUnsafeReadOnlyPtr(s_out);
            var r = LibNezia.nezia_emitter_batch_set_transforms(engine, ptr, (nuint)s_count);
            NeziaException.ThrowIfError(r, "batch set emitter transforms");
        }

        /// <summary>
        /// 全ネイティブリソースを解放する。<see cref="NeziaEngine.Shutdown"/> から呼ばれる。
        /// 二重呼び出しは安全。
        /// </summary>
        internal static void Shutdown()
        {
            if (s_transforms.isCreated) s_transforms.Dispose();
            if (s_entries.IsCreated) s_entries.Dispose();
            if (s_out.IsCreated) s_out.Dispose();
            if (s_owners.Length > 0) Array.Clear(s_owners, 0, s_owners.Length);
            s_count = 0;
            s_capacity = 0;
        }

        [BurstCompile]
        private struct GatherJob : IJobParallelForTransform
        {
            public NativeArray<EntryData> entries;
            [WriteOnly] public NativeArray<NeziaEmitterTransform> output;
            public float dt;

            public void Execute(int i, TransformAccess t)
            {
                var p = t.position;
                var f = t.rotation * Vector3.forward;
                var entry = entries[i];

                Vector3 v = Vector3.zero;
                if (entry.hasPrev != 0 && dt > 0f)
                    v = (p - entry.prevPos) / dt;

                output[i] = new NeziaEmitterTransform
                {
                    emitter = entry.emitter,
                    position = new NeziaVec3 { x = p.x, y = p.y, z = p.z },
                    velocity = new NeziaVec3 { x = v.x, y = v.y, z = v.z },
                    forward = new NeziaVec3 { x = f.x, y = f.y, z = f.z },
                };

                entry.prevPos = p;
                entry.hasPrev = 1;
                entries[i] = entry;
            }
        }
    }
}
