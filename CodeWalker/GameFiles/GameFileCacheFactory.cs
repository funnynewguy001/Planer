


using CodeWalker.Properties;

namespace CodeWalker.GameFiles
{

    public static class GameFileCacheFactory
    {

        public static GameFileCache Create()
        {
            var s = Settings.Default;
            return new GameFileCache(System.Math.Max(s.CacheSize, 6442450944L), System.Math.Max(s.CacheTime, 30.0), GTAFolder.CurrentGTAFolder, GTAFolder.IsGen9, s.DLC, s.EnableMods, s.ExcludeFolders);
        }

    }

}