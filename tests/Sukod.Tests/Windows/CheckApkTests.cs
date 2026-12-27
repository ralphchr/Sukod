namespace Sukod.Tests.Windows;

public class CheckApkTests
{
    private const string Allowed = """
        N: android=http://schemas.android.com/apk/res/android (line=8)
          E: manifest (line=8)
            A: package="io.github.ralphchr.sukod" (Raw: "io.github.ralphchr.sukod")
              E: uses-permission (line=11)
                A: http://schemas.android.com/apk/res/android:name(0x01010003)="android.permission.MANAGE_EXTERNAL_STORAGE" (Raw: "android.permission.MANAGE_EXTERNAL_STORAGE")
              E: uses-permission (line=13)
                A: http://schemas.android.com/apk/res/android:name(0x01010003)="android.permission.PACKAGE_USAGE_STATS" (Raw: "android.permission.PACKAGE_USAGE_STATS")
              E: uses-permission (line=14)
                A: http://schemas.android.com/apk/res/android:name(0x01010003)="android.permission.QUERY_ALL_PACKAGES" (Raw: "android.permission.QUERY_ALL_PACKAGES")
              E: uses-permission (line=16)
                A: http://schemas.android.com/apk/res/android:name(0x01010003)="io.github.ralphchr.sukod.DYNAMIC_RECEIVER_NOT_EXPORTED_PERMISSION" (Raw: "")
              E: uses-permission (line=17)
                A: http://schemas.android.com/apk/res/android:name(0x01010003)="moe.shizuku.manager.permission.API_V23" (Raw: "moe.shizuku.manager.permission.API_V23")
              E: application (line=18)
                  E: provider (line=20)
                    A: http://schemas.android.com/apk/res/android:name(0x01010003)="rikka.shizuku.ShizukuProvider" (Raw: "rikka.shizuku.ShizukuProvider")
                    A: http://schemas.android.com/apk/res/android:permission(0x01010006)="android.permission.INTERACT_ACROSS_USERS_FULL" (Raw: "")
                    A: http://schemas.android.com/apk/res/android:exported(0x01010010)=true
                  E: activity (line=21)
                    A: http://schemas.android.com/apk/res/android:name(0x01010003)="crc649d8c9bae3691083e.MainActivity" (Raw: "")
                    A: http://schemas.android.com/apk/res/android:exported(0x01010010)=true
        """;

    [Theory]
    [InlineData("", true)]
    [InlineData("E: uses-permission (line=90)|A: X:name(0x01010003)=\"android.permission.INTERNET\"", false)]
    [InlineData("E: uses-permission-sdk-23 (line=90)|A: X:name(0x01010003)=\"android.permission.INTERNET\"", false)]
    [InlineData("E: service (line=90)|A: X:name(0x01010003)=\"other.Service\"|A: X:exported(0x01010010)=true", false)]
    [InlineData("E: service (line=90)|A: X:name(0x01010003)=\"other.Service\"|A: X:exported(0x01010010)=false", true)]
    [InlineData("E: instrumentation (line=90)|A: X:name(0x01010003)=\"other.Tests\"", false)]
    public async Task Only_the_known_manifest_passes(string more, bool passes)
    {
        using var folder = new TestFolder();
        var tools = Directory.CreateDirectory(Path.Combine(folder.Path, "build-tools", "36.0.0")).FullName;
        var added = more.Replace("|", "\n        ").Replace("X:", "http://schemas.android.com/apk/res/android:");
        File.WriteAllText(Path.Combine(folder.Path, "manifest"), $"{Allowed}\n      {added}\n".ReplaceLineEndings("\n"));
        File.WriteAllText(Path.Combine(tools, "aapt2"), "#!/bin/sh\ncat \"$ANDROID_HOME/manifest\"\n");

        var (status, output) = await GitShell.RunAsync([Script(), "some.apk"], ("ANDROID_HOME", folder.Path.Replace('\\', '/')));

        Assert.True(status == 0 == passes, output);
    }

    private static string Script()
    {
        var folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "Sukod.slnx")))
            folder = Path.GetDirectoryName(folder)!;
        return Path.Combine(folder, "tools", "check-apk.sh").Replace('\\', '/');
    }
}
