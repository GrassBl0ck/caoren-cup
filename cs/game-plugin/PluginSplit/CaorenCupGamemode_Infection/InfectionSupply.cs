using System.Numerics;

namespace CaorenCup.Gamemodes.Infection;

// Pure game-thread relay: the map owns native entities, equipment owns rewards/tickets.
internal interface IInfectionSupplyWorld
{
    Vector3? FindLanding(Func<Vector3, bool> vacant);
    bool Create(string id, Vector3 floor);
    bool Exists(string id);
    bool Touches(InfectionPlayer player, Vector3 floor);
    void Remove(string id);
    void Clear();
}

internal sealed class InfectionSupply(InfectionEquipment equipment, IInfectionSupplyWorld world, double interval)
{
    private sealed record Drop(Vector3 Floor, InfectionEquipment.Box Ticket);
    private readonly Dictionary<string, Drop> _drops = [];
    private InfectionRoundId? _round;
    private double _due;
    private long _count;

    internal void Open(InfectionRoundId round)
    {
        Close();
        _round = round;
        _due = round.Deadline - InfectionRound.DurationSeconds + interval;
        _count = 0;
    }

    internal void Pulse(InfectionRoundState round, double now, IReadOnlyList<InfectionPlayer> live)
    {
        if (!ReferenceEquals(round.Identity, _round) || !round.IsOpenAt(now)) return;
        foreach (var (id, box) in _drops.ToArray())
        {
            if (!world.Exists(id)) { Remove(id, box); continue; }
            foreach (var player in live)
            {
                if (!ReferenceEquals(round.Identity, _round)) return;
                if (!world.Touches(player, box.Floor) || equipment.Consume(box.Ticket, player.Id) == InfectionBoxEffect.Rejected)
                    continue;
                Remove(id, box); // An unavailable reward consumes its roll too; it never gets redrawn.
                break;
            }
        }
        if (now < _due || !ReferenceEquals(round.Identity, _round)) return;
        _due = now + interval; // No catch-up on hitch, and no new drop at the closing boundary.
        if (world.FindLanding(p => _drops.Values.All(b => Vector3.DistanceSquared(b.Floor, p) >= 56 * 56)) is not { } floor ||
            equipment.RegisterBox() is not { } ticket) return;
        var key = (++_count).ToString(System.Globalization.CultureInfo.InvariantCulture);
        _drops.Add(key, new(floor, ticket)); // Own a partial native creation if it throws.
        if (!world.Create(key, floor)) Remove(key, _drops[key]);
    }

    private void Remove(string id, Drop box)
    {
        equipment.CancelBox(box.Ticket);
        world.Remove(id);
        _drops.Remove(id);
    }

    internal void Close()
    {
        _round = null;
        foreach (var box in _drops.Values) equipment.CancelBox(box.Ticket);
        _drops.Clear();
        world.Clear(); // Retains failed native removals independently for a cleanup retry.
    }
}

internal static class InfectionWorldMarker
{
    internal static IReadOnlyList<CurtainBand> Box(Vector3 floor, float halfWidth, float height, System.Drawing.Color color)
    {
        var corners = new Vector3[] { new(-halfWidth, -halfWidth, 2), new(-halfWidth, halfWidth, 2),
            new(halfWidth, halfWidth, 2), new(halfWidth, -halfWidth, 2) };
        var up = new Vector3(0, 0, height);
        var bands = new CurtainBand[12];
        for (int i = 0; i < 4; i++)
        {
            var a = floor + corners[i];
            var b = floor + corners[(i + 1) % 4];
            bands[i * 3] = new(a, b, color);
            bands[i * 3 + 1] = new(a + up, b + up, color);
            bands[i * 3 + 2] = new(a, a + up, color);
        }
        return bands;
    }
}

internal readonly record struct InfectionBoxContact(float HalfWidth, float Height)
{
    // Compare occupied volumes, not a sphere around waist height (which could reach another floor).
    internal bool Overlaps(Vector3 floor, Vector3 feet, float playerHeight) =>
        Math.Abs(floor.X - feet.X) <= HalfWidth + 16 && Math.Abs(floor.Y - feet.Y) <= HalfWidth + 16 &&
        feet.Z < floor.Z + Height + 2 && feet.Z + playerHeight > floor.Z;
}
