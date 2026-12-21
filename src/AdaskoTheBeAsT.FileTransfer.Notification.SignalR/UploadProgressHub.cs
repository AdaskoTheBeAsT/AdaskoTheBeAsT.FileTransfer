using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace AdaskoTheBeAsT.FileTransfer.Notification.SignalR;

/// <summary>Authenticated SignalR hub delivering user-scoped upload progress notifications.</summary>
[Authorize]
public sealed class UploadProgressHub : Hub;
