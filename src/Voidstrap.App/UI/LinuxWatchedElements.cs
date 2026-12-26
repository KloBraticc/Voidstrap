using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace Voidstrap.UI;

// Watching a property keeps the element in memory, and with it the whole window around it. The unloaded event that ends
// the watching does not reach every element of a window that closed, so those are looked for here from time to time.
internal sealed class LinuxWatchedElements<T>(Action<T> stopWatching)
    where T : FrameworkElement
{
    private const long SweepInterval = 5_000;

    private readonly HashSet<T> _elements = new(ReferenceEqualityComparer.Instance);

    private long _nextSweep;

    public bool Add(T element)
    {
        if (Voidstrap.Utility.Platform.UsesLinuxHost && Environment.TickCount64 >= _nextSweep)
        {
            _nextSweep = Environment.TickCount64 + SweepInterval;
            Sweep();
        }
        return _elements.Add(element);
    }

    public bool Remove(T element) => _elements.Remove(element);

    private void Sweep()
    {
        foreach (T element in _elements.Where(static element => !element.IsLoaded).ToArray())
        {
            _elements.Remove(element);
            stopWatching(element);
        }
    }
}
