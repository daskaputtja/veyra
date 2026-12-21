using System.Collections.ObjectModel;

namespace Veyra.Presentation.ViewModels;

/// <summary>Brings an on-screen list in line with a fresh read while touching as little of it as possible.</summary>
public static class Reconcile
{
    /// <summary>
    /// Makes <paramref name="target"/> equal <paramref name="fresh"/>: items are matched by id, moved into place, replaced
    /// only when their signature changed, inserted when new and removed when gone. Unchanged items keep their instance,
    /// so the controls showing them keep their state (a row's scroll position, for one).
    /// </summary>
    public static void ById<T>(ObservableCollection<T> target, IReadOnlyList<T> fresh, Func<T, string> id, Func<T, string> signature)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(fresh);
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(signature);
        for (int i = 0; i < fresh.Count; i++)
        {
            T item = fresh[i];
            string key = id(item);
            int existing = -1;
            for (int j = i; j < target.Count; j++)
            {
                if (id(target[j]) == key)
                {
                    existing = j;
                    break;
                }
            }

            if (existing < 0)
            {
                target.Insert(i, item);
                continue;
            }

            if (existing != i)
            {
                target.Move(existing, i);
            }

            if (signature(target[i]) != signature(item))
            {
                target[i] = item;
            }
        }

        while (target.Count > fresh.Count)
        {
            target.RemoveAt(target.Count - 1);
        }
    }
}
