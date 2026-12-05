using System.Diagnostics;
using System.IO;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Engine;

internal sealed class ActionLauncher(string executable, Action<ProcessStartInfo>? start = null)
{
    private readonly string _executable = Path.GetFullPath(executable);
    private readonly string _baseDirectory = Path.GetDirectoryName(Path.GetFullPath(executable))!;
    internal static Action<ActionLaunchRequest, Func<bool>> Create()
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native launch requires an explicit test replacement");
        var prepare = new ActionLauncher(Environment.ProcessPath!); var run = ActionProcessRunner.Create();
        return (request, cancelled) => {
            if (cancelled()) throw new OperationCanceledException(); var info = prepare.Prepare(request);
            string directory = request.UseStartupToken && request.WorkingDirectory.Length == 0 &&
                info.FileName.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? "1" : info.WorkingDirectory;
            var result = run(new(info.FileName, info.Arguments, directory.Length == 0 ? "0" : directory,
                request.WindowStyle, request.RunAs, ActivateIfRunning: request.ActivateIfRunning) {
                    Interactive = request.Interactive, UseStartupToken = request.UseStartupToken
                }, cancelled).GetAwaiter().GetResult();
            if (!result.Success) throw new InvalidOperationException(result.Error);
        };
    }
    internal void Launch(ActionLaunchRequest request, Func<bool> cancelled)
    {
        if (cancelled()) throw new OperationCanceledException();
        var info = Prepare(request);
        if (cancelled()) throw new OperationCanceledException();
        (start ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable")))(info);
    }
    internal ProcessStartInfo Prepare(ActionLaunchRequest request)
    {
        LaunchOperation operation = request.Kind switch {
            ActionLaunchKind.Program => new StartProgramOperation { Target = request.Target, Arguments = request.Arguments, WorkingDirectory = request.WorkingDirectory,
                RunAs = request.RunAs, ActivateIfRunning = request.ActivateIfRunning, WindowStyle = request.WindowStyle, AlternativePath = request.AlternativePath },
            ActionLaunchKind.File => new OpenFileOperation { Target = request.Target },
            ActionLaunchKind.Folder => new OpenFolderOperation { Target = request.Target },
            _ => throw new InvalidDataException(Strings.Get("Input_Invalid")),
        };
        ActionLaunch.Request(operation);
        if (request.RunAs && !request.Interactive && !request.UseStartupToken) throw new InvalidOperationException(Strings.Get("Flow_RunOptionsUnavailable"));
        if (request.Kind != ActionLaunchKind.Program && (request.Arguments != "" || request.WorkingDirectory != "" || request.RunAs
            || request.ActivateIfRunning || request.WindowStyle != "0" || request.AlternativePath != ""))
            throw new InvalidDataException(Strings.Get("Input_Invalid"));
        string target = LaunchTarget.NormalizeTarget(request.Target);
        if (request.Kind == ActionLaunchKind.Program) target = LaunchTarget.ResolveLaunchTarget(target, request.AlternativePath);
        // Shell URI handlers belong to their explicit operation, never to a file or program path.
        if (target.Length == 0 || target.Contains('"') || Uri.TryCreate(target, UriKind.Absolute, out var uri) && (!uri.IsFile || target.StartsWith("file:", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException(Strings.Get("Input_Invalid") + " " + Strings.Get("Ed_Target"));
        bool namedProgram = request.Kind == ActionLaunchKind.Program && !Path.IsPathRooted(target) && target.IndexOfAny(['\\', '/']) < 0;
        if (!namedProgram) target = Path.GetFullPath(target, _baseDirectory);
        if (LaunchTarget.IsSelfTarget(target, [_executable]) || namedProgram
            && (string.Equals(target, Path.GetFileName(_executable), StringComparison.OrdinalIgnoreCase)
                || string.Equals(target, Path.GetFileNameWithoutExtension(_executable), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(Strings.Lf("Warn_SelfSkip", target));
        if (request.Kind == ActionLaunchKind.File && !File.Exists(target)) throw new FileNotFoundException(Strings.Get("Input_Invalid"), target);
        if (request.Kind == ActionLaunchKind.Folder && !Directory.Exists(target)) throw new DirectoryNotFoundException(target);
        if (request.Kind == ActionLaunchKind.Program && (!namedProgram && !File.Exists(target) || Directory.Exists(namedProgram ? Path.Combine(_baseDirectory, target) : target)))
            throw new FileNotFoundException(Strings.Get("Input_Invalid"), target);
        string directory = LaunchTarget.NormalizeTarget(request.WorkingDirectory);
        if (directory != "") directory = Path.GetFullPath(directory, _baseDirectory);
        else directory = namedProgram ? _baseDirectory : request.Kind == ActionLaunchKind.Folder ? target : Path.GetDirectoryName(target)!;
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException(directory);
        string arguments = request.Arguments;
        if (request.Kind == ActionLaunchKind.Program && LaunchTarget.IsPowerShellScript(target)) {
            arguments = LaunchTarget.PowerShellFileArgs(target, arguments);
            target = LaunchTarget.PowerShellExeFor(target) ?? throw new InvalidOperationException(Strings.Get("Err_ScriptNeedsPwsh"));
        }
        return new(target) { UseShellExecute = !(request.UseStartupToken && !request.Interactive &&
                target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)), Arguments = arguments, WorkingDirectory = directory,
            Verb = request.RunAs && request.Interactive ? "runas" : "", WindowStyle = request.WindowStyle switch {
                "1" => ProcessWindowStyle.Hidden, "2" => ProcessWindowStyle.Minimized, "3" => ProcessWindowStyle.Maximized, _ => ProcessWindowStyle.Normal } };
    }
}
