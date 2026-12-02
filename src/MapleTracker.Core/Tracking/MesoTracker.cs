namespace MapleTracker.Core.Tracking;

public sealed record MesoStats(
    long? Inventory,
    long? NetChange,
    long PickedUp,
    double PickedUpPerHour,
    double? NetPerHour,
    MesoCheck? Check = null);

/// <summary>
/// Pickup messages checked against the inventory: over the stretches between two inventory readings in which
/// the inventory did not go down (no visible spending), what the pickup messages added up to and how much the
/// inventory really rose. <see cref="Difference"/> above zero: messages counted too often (or spending hidden
/// by pickups); below zero: messages missed.
/// </summary>
public sealed record MesoCheck(int Stretches, long InventoryGain, long PickedUp)
{
    public long Difference => PickedUp - InventoryGain;
}

/// <summary>
/// Two independent sources:
/// <list type="bullet">
/// <item>Inventory meso count (exact, only while the inventory is open): net change, which includes spending.</item>
/// <item>"You have gained mesos" pickup messages (best effort): gross mesos picked up.</item>
/// </list>
/// </summary>
public sealed class MesoTracker(TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly DateTimeOffset _start = (time ?? TimeProvider.System).GetUtcNow();
    private long? _first;
    private DateTimeOffset _firstAt;
    private long? _latest;
    private long? _pending;
    private long _pickedUpAtLatest;
    private MesoCheck? _check;

    public long PickedUp { get; private set; }

    public void AddPickup(long mesos)
    {
        if (mesos > 0) PickedUp += mesos;
    }

    /// <summary>An inventory reading. A changed value must be read twice in a row before it counts.</summary>
    public bool FeedInventory(long mesos)
    {
        if (mesos < 0) return false;
        if (mesos == _latest)
        {
            _pending = null;
            return true;
        }
        if (_pending != mesos)
        {
            _pending = mesos;
            return false;
        }
        _pending = null;
        if (_first is null)
        {
            _first = mesos;
            _firstAt = _time.GetUtcNow();
        }
        if (_latest is { } before && mesos >= before)
        {
            var c = _check ?? new MesoCheck(0, 0, 0);
            _check = new MesoCheck(c.Stretches + 1, c.InventoryGain + (mesos - before), c.PickedUp + (PickedUp - _pickedUpAtLatest));
        }
        _latest = mesos;
        _pickedUpAtLatest = PickedUp;
        return true;
    }

    public MesoStats Stats(TimeSpan playTime)
    {
        var hours = Math.Max(playTime.TotalHours, 1.0 / 3600);
        long? net = _first is { } f && _latest is { } l ? l - f : null;
        var netHours = (_time.GetUtcNow() - _firstAt).TotalHours;
        double? netPerHour = net is { } n && _first is not null && netHours > 1.0 / 60 ? n / netHours : null;
        return new MesoStats(_latest, net, PickedUp, PickedUp / hours, netPerHour, _check);
    }
}
