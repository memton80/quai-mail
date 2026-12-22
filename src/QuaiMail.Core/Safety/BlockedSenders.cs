using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using QuaiMail.Core.Storage;

namespace QuaiMail.Core.Safety;

/// <summary>
/// Expéditeurs bloqués (<c>%LOCALAPPDATA%\QuaiMail\blocked-senders.json</c>), sur cet ordinateur seulement : leurs nouveaux
/// mails vont dans les indésirables sans notification. Jamais supprimés : une erreur se rattrape.
/// </summary>
public sealed class BlockedSenders : SenderListStore
{
    public BlockedSenders(AppPaths paths, ILogger<BlockedSenders>? logger = null)
        : base(paths.BlockedSendersFile, logger ?? NullLogger<BlockedSenders>.Instance)
    {
    }

    public bool IsBlocked(string? address) => Contains(address);

    /// <returns><c>false</c> si l'adresse est invalide ou déjà bloquée.</returns>
    public bool Block(string? address) => AddAddress(address);
}
