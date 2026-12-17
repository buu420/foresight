using System.Security.Cryptography;

namespace ChronoTriggerAccessibility.Mod.AudioDescriptions;

public static class StoryActionAssets
{
    public const string SupportedResourceHash = "09914BF4A8944C0708C947E7EB5683AEE4ED48BC6D5D1D75FA07B68131653C7E";

    private const string Portuguese16ContentHash = "246D47A6B00795C6022762D4199075532B6297398F6551E4C63F44BD49756A16";

    // Keep file I/O, decoding and decompression off the startup and field threads.
    public static Task<bool> VerifyAsync(string gameRoot, Action<string> diagnostic) => Task.Run(() =>
    {
        try
        {
            using var source = new FileStream(Path.Combine(gameRoot, "resources.bin"), FileMode.Open,
                FileAccess.Read, FileShare.Read, 131072, FileOptions.SequentialScan);
            if (source.Length == 437164935 && Convert.ToHexString(SHA256.HashData(source)) == SupportedResourceHash)
            {
                diagnostic("Story action graphics and scripts: supported resource hash verified.");
                return true;
            }
            var supported = source.Length <= 512L * 1024 * 1024 &&
                StoryResourceArchive.ContentHash(source, 9509) == Portuguese16ContentHash;
            diagnostic(supported
                ? "Story action graphics and scripts: PT-BR v1.6 resource contents verified."
                : "Story action descriptions unavailable: resources.bin differs from the reviewed graphics and scripts.");
            return supported;
        }
        catch (Exception exception)
        {
            try { diagnostic($"Story action resource verification failed: {exception.GetType().Name}: {exception.Message}"); }
            catch (Exception) { }
            return false;
        }
    });
}
