using System.Text;
using Microsoft.AspNetCore.Http;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore.Test;

internal sealed class NoOpHttpUploadSource : IHttpUploadSource
{
    private static readonly byte[] Payload = Encoding.UTF8.GetBytes("hello");

    public UploadLimits DefaultLimits => new();

    public void ConfigureRequest(
        HttpContext context,
        UploadLimits effectiveLimits)
    {
    }

    public IUploadProgress CreateProgress(
        HttpContext context,
        IUploadProgress progress) => progress;

    public async Task<IReadOnlyList<UploadField>> ReceiveAsync(
        HttpContext context,
        UploadWorkspace workspace,
        IUploadProgress progress,
        CancellationToken cancellationToken)
    {
        var (_, output) = workspace.CreateFile(new IncomingUpload("files", "sample.txt"));
        await using (output.ConfigureAwait(false))
        {
            await output.WriteAsync(Payload, cancellationToken).ConfigureAwait(false);
        }

        return [];
    }
}
