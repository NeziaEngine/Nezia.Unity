using NUnit.Framework;
using Nezia.Unity.Editor;

namespace Nezia.Unity.Editor.Tests
{
    /// <summary>
    /// Editor 拡張の最低限のスモークテスト（型解決のみ）。
    /// </summary>
    public sealed class NeziaEditorSmokeTests
    {
        [Test]
        public void NeziaAudioImporter_TypeIsResolvable()
        {
            Assert.IsNotNull(typeof(NeziaAudioImporter));
        }

        [Test]
        public void ReplaceAudioSourcesMenu_TypeIsResolvable()
        {
            Assert.IsNotNull(typeof(ReplaceAudioSourcesMenu));
        }

        /// <summary>
        /// プロファイラ構造体のサイズが core 側 (crates/ffi/src/profiler.rs の const assert) と
        /// 一致すること。core の ABI 変更に生成バインディングが追従していないと失敗する。
        /// </summary>
        [Test]
        public void ProfilerNativeStructs_MatchCoreLayout()
        {
            Assert.AreEqual(24, NeziaProfiler.NativeBusSize);
            Assert.AreEqual(52, NeziaProfiler.NativeSourceSize);
        }
    }
}
