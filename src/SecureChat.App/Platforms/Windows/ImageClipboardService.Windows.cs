using Windows.Storage.Streams;

namespace SecureChat.App.Services;

public sealed partial class ImageClipboardService
{
    private static InMemoryRandomAccessStream? _clipboardStream;

    private partial async Task CopyCoreAsync(byte[] bytes, string contentType)
    {
        var stream = new InMemoryRandomAccessStream();
        try
        {
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                await writer.FlushAsync();
                _ = writer.DetachStream();
            }

            stream.Seek(0);
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
            Windows.ApplicationModel.DataTransfer.Clipboard.Flush();

            var previous = _clipboardStream;
            _clipboardStream = stream;
            previous?.Dispose();
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }
}
