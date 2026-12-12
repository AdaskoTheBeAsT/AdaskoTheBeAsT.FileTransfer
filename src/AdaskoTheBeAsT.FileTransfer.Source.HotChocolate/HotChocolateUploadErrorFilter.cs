using HotChocolate;
using HotChocolate.Execution;

namespace AdaskoTheBeAsT.FileTransfer.Source.HotChocolate;

/// <summary>Translates <see cref="UploadRejectedException"/> failures thrown by GraphQL resolvers into structured GraphQL errors.</summary>
public sealed class HotChocolateUploadErrorFilter : IErrorFilter
{
    /// <inheritdoc />
    public IError OnError(IError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (error.Exception is UploadRejectedException rejected)
        {
            var name = rejected.Error.ToString();
            return error
                .WithMessage(name)
                .WithCode(HotChocolateUploadErrorMapper.ToErrorCode(rejected.Error))
                .SetExtension(HotChocolateUploadErrorMapper.UploadErrorExtensionKey, name)
                .WithException(null);
        }

        return error;
    }
}
