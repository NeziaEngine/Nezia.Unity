using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace Nezia.Unity.Editor
{
    /// <summary>音声ファイルを import するときの圧縮。値は保存されるので変えない。</summary>
    public enum NeziaAudioCompression
    {
        [InspectorName("しない (元のファイルのまま)")] None = 0,
        [InspectorName("高音質 (16bit の約 1/2)")] High = 1,
        [InspectorName("中 (16bit の約 1/3)")] Medium = 2,
        [InspectorName("小さい (16bit の 1/4)")] Low = 3,
    }

    /// <summary>圧縮をプラットフォームごとに変えるときの区分。値は保存されるので変えない。</summary>
    public enum NeziaAudioPlatform
    {
        Standalone = 0,
        Android = 1,
        [InspectorName("iOS")] IOS = 2,
    }

    /// <summary>
    /// 音声ファイルの import の設定 (プロジェクト全体)。<c>Project Settings &gt; Nezia</c> で編集する。
    ///
    /// <para>
    /// 音声の import は、ほかのアセットより先に走ることがある。アセットとして持つとその時点で
    /// 読めないので、<c>ProjectSettings/</c> のファイルを直接読む。変更は custom dependency で伝え、
    /// 圧縮が変わるプラットフォームの音声だけを import し直す。
    /// </para>
    /// </summary>
    internal sealed class NeziaAudioImportSettings : ScriptableObject
    {
        internal const string FilePath = "ProjectSettings/NeziaAudioImport.asset";

        /// <summary>
        /// 設定ファイルが無いときの圧縮。ブラインド試聴に合格したら <c>High</c> にする
        /// (nezia-core docs/design/core/adpcm.md)。
        /// </summary>
        internal const NeziaAudioCompression DefaultCompression = NeziaAudioCompression.None;

        [Serializable]
        internal struct PlatformOverride
        {
            public NeziaAudioPlatform platform;
            public NeziaAudioCompression compression;
        }

        [SerializeField, Tooltip("音声ファイルを import するときの圧縮。音質が高いほど大きい。")]
        internal NeziaAudioCompression compression = DefaultCompression;

        [SerializeField, Tooltip("プラットフォームごとに変えるときだけ足す。選ばなかった音質のデータはビルドに入らない。")]
        internal List<PlatformOverride> platformOverrides = new();

        /// <summary>ファイルから読む (無ければ既定値)。import のワーカープロセスからも呼べる。</summary>
        internal static NeziaAudioImportSettings Load()
        {
            if (File.Exists(FilePath))
                foreach (var o in InternalEditorUtility.LoadSerializedFileAndForget(FilePath))
                    if (o is NeziaAudioImportSettings settings)
                    {
                        settings.hideFlags = HideFlags.DontSave;
                        return settings;
                    }
            var created = CreateInstance<NeziaAudioImportSettings>();
            created.hideFlags = HideFlags.DontSave;
            return created;
        }

        /// <summary>保存し、圧縮が変わる音声を import し直す。</summary>
        internal void SaveAndReimport()
        {
            InternalEditorUtility.SaveToSerializedFileAndForget(new UnityEngine.Object[] { this }, FilePath, true);
            Register(this);
            AssetDatabase.Refresh();
        }

        internal NeziaAudioCompression For(NeziaAudioPlatform? platform)
        {
            foreach (var o in platformOverrides)
                if (o.platform == platform) return o.compression;
            return compression;
        }

        /// <summary>圧縮を決め、設定が変わったら import し直すように <paramref name="ctx"/> へ伝える。</summary>
        internal static NeziaAudioCompression Resolve(UnityEditor.AssetImporters.AssetImportContext ctx)
        {
            var platform = PlatformOf(ctx.selectedBuildTarget);
            ctx.DependsOnCustomDependency(DependencyName(platform));
            var settings = Load();
            try { return settings.For(platform); }
            finally { DestroyImmediate(settings); }
        }

        /// <summary>
        /// 試聴用: 今のプラットフォームと同じ圧縮で読み込ませる <c>nezia-cli load</c> の引数。
        /// 圧縮しなければ空 (圧縮を知らない版の CLI でも動く)。
        /// </summary>
        internal static string PreviewLoadFlags()
        {
            var settings = Load();
            var compression = settings.For(PlatformOf(EditorUserBuildSettings.activeBuildTarget));
            DestroyImmediate(settings);
            return compression switch
            {
                NeziaAudioCompression.High => " --storage adpcm --max-layer high",
                NeziaAudioCompression.Medium => " --storage adpcm --max-layer mid",
                NeziaAudioCompression.Low => " --storage adpcm --max-layer base",
                _ => string.Empty,
            };
        }

        private static NeziaAudioPlatform? PlatformOf(BuildTarget target) => BuildPipeline.GetBuildTargetGroup(target) switch
        {
            BuildTargetGroup.Standalone => NeziaAudioPlatform.Standalone,
            BuildTargetGroup.Android => NeziaAudioPlatform.Android,
            BuildTargetGroup.iOS => NeziaAudioPlatform.IOS,
            _ => null,
        };

        private static string DependencyName(NeziaAudioPlatform? platform)
            => "jp.nezia.unity/audio-compression/" + (platform?.ToString() ?? "Other");

        [InitializeOnLoadMethod]
        internal static void RegisterOnLoad()
        {
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;
            var settings = Load();
            Register(settings);
            DestroyImmediate(settings);
        }

        private static void Register(NeziaAudioImportSettings settings)
        {
            Register(null);
            foreach (NeziaAudioPlatform platform in Enum.GetValues(typeof(NeziaAudioPlatform))) Register(platform);

            void Register(NeziaAudioPlatform? platform) => AssetDatabase.RegisterCustomDependency(
                DependencyName(platform), Hash128.Compute((int)settings.For(platform)));
        }
    }
}
