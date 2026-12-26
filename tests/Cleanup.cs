using System;
using System.IO;

namespace Pd200x;

sealed partial class Host
{
    static void CheckCleanup()
    {
        var folder = Directory.CreateTempSubdirectory("danonomic-test-").FullName;
        string Put(string name) { var p = Path.Combine(folder, name); File.WriteAllText(p, "x"); return p; }
        string old = Put("Danono_Mic_Setup_3.4.2.exe"), same = Put("Danono_Mic_Setup_3.4.3.exe"),
            newer = Put("Danono_Mic_Setup_3.4.4.exe"), other = Put("notes.txt"), locked = Put("Danono_Mic_Setup_3.4.1.exe");
        using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            Update.Cleanup(folder, new Version(3, 4, 3));
        Check(!File.Exists(old) && !File.Exists(same), "C3 used installers deleted");
        Check(File.Exists(newer) && File.Exists(other) && File.Exists(locked), "C3 newer, unrelated and busy files kept");
        Update.Cleanup(Path.Combine(folder, "missing"), new Version(3, 4, 3));
        Directory.Delete(folder, true);
    }
}