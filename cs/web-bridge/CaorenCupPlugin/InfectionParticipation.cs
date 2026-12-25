namespace CaorenCupPlugin;

// Elapsed seconds within the playable round. A disconnected interval belongs to neither side.
internal sealed class InfectionParticipation
{
    internal sealed class Span(int side, double start)
    {
        public int Side { get; } = side;
        public double From { get; } = start;
        public double To { get; set; } = start;
        public int Damage { get; set; }
        public int Kills { get; set; }
        public int Deaths { get; set; }
        public int Revives { get; set; }
        public int Infections { get; set; }
        public int EffectiveKills { get; set; }
    }

    public List<Span> Segments { get; } = [];
    private Span? _current;
    private Span? _guard;
    private Span? _convertedBeforeDeath;

    public void Join(int side, double at)
    {
        if (_current != null || side is not (2 or 3)) return;
        _current = new Span(side, at);
        if (side == 3) _guard = _current;
        Segments.Add(_current);
    }

    public void Leave(double at)
    {
        if (_current == null) return;
        _current.To = Math.Max(_current.From, at);
        _current = null;
        _convertedBeforeDeath = null;
    }

    public void Convert(double at, bool deathRecorded)
    {
        if (_current is not { Side: 3 } previous) return;
        Leave(at);
        Join(2, at);
        // The infection callback and the ordinary death hook can run in either order.
        if (!deathRecorded) _convertedBeforeDeath = previous;
    }

    public void Death()
    {
        var span = _convertedBeforeDeath ?? _current;
        if (span != null) span.Deaths++;
        _convertedBeforeDeath = null;
    }

    public void Respawn() { if (_current != null) _current.Revives++; }
    public void InfectedOpponent() { if (_current != null) _current.Infections++; }
    public void Damage(int amount) { if (_current != null) _current.Damage += amount; }
    public void Kill() { if (_current != null) _current.Kills++; }
    // The infection rules may credit the last guard even after a simultaneous conversion.
    public void EffectiveKill() { if (_guard != null) _guard.EffectiveKills++; }
}
