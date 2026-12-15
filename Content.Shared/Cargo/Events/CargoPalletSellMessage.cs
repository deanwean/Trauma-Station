using Robust.Shared.Serialization;

namespace Content.Shared.Cargo.Events;

/// <summary>
/// Raised on a client request pallet sale
/// </summary>
[Serializable, NetSerializable]
public sealed class CargoPalletSellMessage : BoundUserInterfaceMessage
{
    public bool PayInCash { get; }

    public CargoPalletSellMessage(bool payInCash = false)
    {
        PayInCash = payInCash;
    }
}
