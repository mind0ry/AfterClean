using System.Diagnostics;
using AfterClean.Core.Installers;
using AfterClean.Windows.Installers;

namespace AfterClean.Core.Tests.Windows;

/// <summary>Only reads the registry and starts cmd.exe; nothing is installed or changed.</summary>
public class ExeSystemTests
{
    [Fact]
    public void A05_process_is_listed_with_its_parent_and_its_exit_code_is_read_after_it_ended()
    {
        var sut = new ExeSystem();
        using var child = Process.Start(new ProcessStartInfo("cmd.exe", "/c set /p x= & exit 7")
        {
            CreateNoWindow = true,
            RedirectStandardInput = true,
        })!;
        var entry = Assert.Single(sut.GetProcesses(), p => p.Key.Id == child.Id);
        Assert.Equal(Environment.ProcessId, entry.ParentId);
        Assert.Equal(child.StartTime.ToUniversalTime(), entry.Key.StartedAt.UtcDateTime);

        using var opened = sut.TryOpen(entry.Key)!;
        Assert.EndsWith(@"\cmd.exe", opened.Path, StringComparison.OrdinalIgnoreCase);
        Assert.False(opened.IsInstalledProgram);
        Assert.Null(opened.ExitCode);
        Assert.Null(sut.TryOpen(entry.Key with { StartedAt = entry.Key.StartedAt.AddSeconds(-1) }));

        child.StandardInput.WriteLine();
        child.WaitForExit();
        Assert.Equal(7, opened.ExitCode);
        Assert.DoesNotContain(sut.GetProcesses(), p => p.Key == entry.Key);
    }

    [Fact]
    public void Installed_apps_are_read_with_unique_ids()
    {
        var apps = new ExeSystem().GetInstalledApps()!;

        Assert.NotEmpty(apps);
        Assert.Equal(apps.Count, apps.Select(a => a.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.NotNull(new ExeSystem().GetPendingReplacements());
    }

    [Fact]
    public void Version_information_is_read_and_a_missing_file_gives_nothing()
    {
        var info = new ExeSystem().TryReadInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))!;

        Assert.Contains("Microsoft", info.Company);
        Assert.Null(new ExeSystem().TryReadInfo(@"C:\none\a.exe"));
    }

    [Fact]
    public void A03_only_replacements_count_as_a_pending_restart()
    {
        var pending = ExeSystem.ParsePendingRenames([@"\??\C:\Temp\a", "", @"\??\C:\new.dll", @"!\??\C:\old.dll", "odd"]);

        Assert.Equal([@"\??\C:\new.dll|!\??\C:\old.dll"], pending);
    }

    [Theory]
    [InlineData(@"C:\Program Files\Vendor\Installer\setup.exe", true)]
    [InlineData(@"C:\Program Files\Common\OfficeClickToRun.exe", true)]
    [InlineData(@"C:\Program Files\setup\tool.exe", false)]
    public void A06_installer_names_are_recognized_in_the_file_name_only(string path, bool expected) =>
        Assert.Equal(expected, ExeSystem.IsInstallerName(path));

    [Theory]
    [InlineData(@"""D:\my apps\a\uninst.exe"" /x", @"D:\my apps\a")]
    [InlineData(@"D:\my apps\a\uninst.exe /x", @"D:\my apps\a")]
    [InlineData(@"D:\a\b.ico,0", @"D:\a")]
    [InlineData("MsiExec.exe /X{1}", null)]
    [InlineData("\"", null)]
    [InlineData(null, null)]
    public void A07_program_folder_is_read_from_commands(string? command, string? expected) =>
        Assert.Equal(expected, ExeSystem.GetProgramFolder(command));

    [Theory]
    [InlineData(Environment.SpecialFolder.ProgramFiles, @"Tool\tool.exe", true)]
    [InlineData(Environment.SpecialFolder.LocalApplicationData, @"Programs\Tool\tool.exe", true)]
    [InlineData(Environment.SpecialFolder.LocalApplicationData, @"Temp\is-1.tmp\setup.tmp", false)]
    [InlineData(Environment.SpecialFolder.LocalApplicationData, @"SquirrelTemp\Update.exe", false)]
    [InlineData(Environment.SpecialFolder.ProgramFilesX86, @"Google\Temp\GUM1.tmp\GoogleUpdate.exe", false)]
    [InlineData(Environment.SpecialFolder.System, "msiexec.exe", false)]
    [InlineData(Environment.SpecialFolder.CommonApplicationData, @"Package Cache\x\setup.exe", false)]
    public void A06_unpacked_installer_parts_are_not_installed_programs(
        Environment.SpecialFolder folder, string relative, bool expected) =>
        Assert.Equal(expected, ExeSystem.IsInstalledProgramPath(Path.Combine(Environment.GetFolderPath(folder), relative)));
}
