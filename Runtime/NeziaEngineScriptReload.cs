#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

namespace Nezia.Unity
{
    // (Editor 専用) スクリプトの再コンパイルをまたぐときの、エンジンの停止と再起動。
    //
    // 再コンパイルすると static 変数が消えて、エンジンを止める手段がなくなる。放っておくと、古いエンジンが
    // エディタを閉じるまで音を出し続ける。そのため先に止め、Play Mode 中なら新しいエンジンを起動する。
    // 鳴っていた音と、SetParameter / SetSwitch で書いた値は戻らない。
    public static partial class NeziaEngine
    {
        private const string GenerationKey = "Nezia.Engine.Generation";
        private const string RestartKey = "Nezia.Engine.RestartAfterReload";
        private const string MasterVolumeKey = "Nezia.Engine.MasterVolume";

        // シーンやアセットの OnEnable より前に呼ばれるので、OnEnable から API を使える。
        [InitializeOnLoadMethod]
        private static void OnScriptsLoaded()
        {
            AssemblyReloadEvents.beforeAssemblyReload += StopBeforeReload;

            // アセットの private な変数は再コンパイルをまたいで残る。世代を 0 からやり直すと、
            // 覚えている古い ID を今のものと取り違える。
            s_generation = SessionState.GetInt(GenerationKey, 0);

            bool restart = SessionState.GetBool(RestartKey, false);
            SessionState.EraseBool(RestartKey);
            if (!restart || !EditorApplication.isPlaying) return;
            s_userMasterVolume = SessionState.GetFloat(MasterVolumeKey, 1f);
            AutoInitialize();
        }

        private static void StopBeforeReload()
        {
            SessionState.SetInt(GenerationKey, s_generation);
            if (!s_initialized) return;
            SessionState.SetBool(RestartKey, EditorApplication.isPlaying);
            SessionState.SetFloat(MasterVolumeKey, s_userMasterVolume);
            // Destroy ではフレームの終わりまで残り、再コンパイルの後に 2 つになる。
            Object.DestroyImmediate(s_pumpObject);
            Shutdown();
        }
    }
}
#endif
