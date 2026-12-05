using System.IO;
using System.Text;
using Clockwork.Engine;

namespace Clockwork.Tests.Native;

public sealed class ActionInputFilesHostTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "cw-input-files-host-" + Guid.NewGuid().ToString("N"));
    public ActionInputFilesHostTests() => Directory.CreateDirectory(_directory);
    public void Dispose() { foreach (string path in Directory.GetFiles(_directory)) File.Delete(path); Directory.Delete(_directory); }
    [Fact]
    public void Multiple_files_produce_one_copy_request_and_a_single_HDROP_list()
    {
        string[] paths = [Path.Combine(_directory, "one &+.txt"), Path.Combine(_directory, "two; %20.txt")]; foreach (string path in paths) File.WriteAllText(path, "owned");
        var request = ActionInputFilesHost.Prepare(paths, false, () => false); Assert.Equal(paths, request.Files); Assert.False(request.Cut);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)request.Files!)[0] = "changed");
        var payloads = ActionClipboardWriteEncoding.Build(request, 65001, () => false); Assert.Equal(15u, payloads[0].StandardFormat);
        Assert.Equal(string.Join('\0', paths) + "\0\0", Encoding.Unicode.GetString(payloads[0].Data[20..]));
    }
    [Fact]
    public void A_missing_later_file_or_multiple_images_cannot_return_a_partial_payload()
    {
        string one = Path.Combine(_directory, "one.txt"), missing = Path.Combine(_directory, "missing.txt"); File.WriteAllText(one, "owned");
        Assert.Throws<FileNotFoundException>(() => ActionInputFilesHost.Prepare([one, missing], false, () => false));
        Assert.ThrowsAny<Exception>(() => ActionInputFilesHost.Prepare([one, missing], true, () => false));
        using var exclusive = new FileStream(one, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }
}
