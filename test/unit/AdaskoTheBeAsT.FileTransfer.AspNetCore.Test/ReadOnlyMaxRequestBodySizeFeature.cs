using Microsoft.AspNetCore.Http.Features;

namespace AdaskoTheBeAsT.FileTransfer.AspNetCore.Test;

internal sealed class ReadOnlyMaxRequestBodySizeFeature : IHttpMaxRequestBodySizeFeature
{
    public bool IsReadOnly => true;

    public long? MaxRequestBodySize { get; set; }
}
