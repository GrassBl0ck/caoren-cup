using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("CaorenCup.GamePlugin.Tests")]

namespace Caoren.AbilityMode;

internal sealed class IstaruRewindTransaction
{
    private readonly Stack<(string Name, Action Undo)> _undo = new();

    public string? StepInProgress { get; private set; }

    public void Apply(string name, Action change, Action undo)
    {
        StepInProgress = name;
        // A mutation can fail after touching the engine; register its inverse first.
        _undo.Push((name, undo));
        change();
        StepInProgress = null;
    }

    public IReadOnlyList<Exception> Rollback()
    {
        var errors = new List<Exception>();
        while (_undo.TryPop(out var step))
        {
            try { step.Undo(); }
            catch (Exception error) { errors.Add(new InvalidOperationException(step.Name, error)); }
        }
        StepInProgress = null;
        return errors;
    }

    public void Commit() => _undo.Clear();
}
