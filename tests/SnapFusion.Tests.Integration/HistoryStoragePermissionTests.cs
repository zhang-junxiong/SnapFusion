using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.History;

namespace SnapFusion.Tests.Integration;

/// <summary>G05: an independently ACL-denied history directory fails safely; the current user profile is untouched.</summary>
public sealed class HistoryStoragePermissionTests
{
    [Fact]
    public void DeniedWriteDirectoryPreservesExistingHistoryAndLeavesNoPartialFiles()
    {
        string root = Path.Combine(Path.GetTempPath(), "SnapFusionHistoryAcl", Guid.NewGuid().ToString("N"));
        string history = Path.Combine(root, "history");
        Directory.CreateDirectory(root);
        try
        {
            byte[] first = Encode(8, 8), second = Encode(9, 9);
            var token = TestContext.Current.CancellationToken;
            using var repository = new HistoryRepository(history, capacityBytes: 8 * 1024 * 1024);
            var entry = repository.Save(first, cancellationToken: token);
            var directory = new DirectoryInfo(history);
            string originalSddl = directory.GetAccessControl()
                .GetSecurityDescriptorSddlForm(AccessControlSections.Access);
            var identity = WindowsIdentity.GetCurrent().User
                ?? throw new InvalidOperationException("The test process has no Windows user SID.");
            var deny = new FileSystemAccessRule(identity,
                FileSystemRights.CreateFiles | FileSystemRights.CreateDirectories |
                FileSystemRights.WriteData | FileSystemRights.AppendData,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Deny);
            var security = directory.GetAccessControl();
            security.AddAccessRule(deny);
            directory.SetAccessControl(security);
            try
            {
                int before = Directory.GetFiles(history, "*", SearchOption.AllDirectories).Length;
                var error = Record.Exception(() => repository.Save(second, cancellationToken: token));
                Assert.True(error is UnauthorizedAccessException or IOException,
                    $"A denied history directory must fail the save, actual: {error?.GetType().Name ?? "none"}.");
                Assert.Equal(first, repository.ReadPng(entry.Id, token));
                Assert.Equal(before, Directory.GetFiles(history, "*", SearchOption.AllDirectories).Length);
                Assert.Empty(Directory.GetFiles(history, "*.tmp", SearchOption.AllDirectories));
            }
            finally
            {
                var restore = directory.GetAccessControl();
                restore.SetSecurityDescriptorSddlForm(originalSddl, AccessControlSections.Access);
                directory.SetAccessControl(restore);
            }
            var saved = repository.Save(second, cancellationToken: token);
            Assert.Equal(second, repository.ReadPng(saved.Id, token));
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
            catch (UnauthorizedAccessException) { throw new InvalidOperationException("The ACL test directory could not be restored for cleanup."); }
        }
    }

    private static byte[] Encode(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (int index = 0; index < pixels.Length; index += 4)
        {
            pixels[index] = (byte)(index % 251); pixels[index + 1] = 127; pixels[index + 2] = 31; pixels[index + 3] = 255;
        }
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        image.Freeze();
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream(); encoder.Save(stream); return stream.ToArray();
    }
}
