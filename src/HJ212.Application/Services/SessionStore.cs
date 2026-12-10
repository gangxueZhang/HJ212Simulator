using HJ212.Application.Ports;
using HJ212.Domain.Session;

namespace HJ212.Application.Services;

public sealed class SessionStore : ISessionStore
{
    private readonly Dictionary<string, Interaction> _items = new();
    private readonly Dictionary<string, string> _dataAliases = new(StringComparer.Ordinal);

    public void Save(Interaction interaction)
    {
        lock (_items)
        {
            _items[interaction.RequestQn] = interaction;
            foreach (var qn in interaction.DataQns) _dataAliases[qn] = interaction.RequestQn;
        }
    }

    public Interaction? Get(string qn)
    {
        lock (_items) return _items.GetValueOrDefault(qn);
    }

    public Interaction? GetByDataQn(string qn)
    {
        lock (_items)
            return _dataAliases.TryGetValue(qn, out var requestQn) ? _items.GetValueOrDefault(requestQn) : null;
    }

    public void TrackDataQn(string requestQn, string dataQn)
    {
        lock (_items) _dataAliases[dataQn] = requestQn;
    }

    public IReadOnlyList<Interaction> All
    {
        get { lock (_items) return _items.Values.ToArray(); }
    }

    public IReadOnlyList<string> PurgeExpired(TimeSpan timeout)
    {
        var expired = new List<string>();
        lock (_items)
        {
            foreach (var interaction in _items.Values.ToArray())
            {
                if (!interaction.IsExpired(timeout)) continue;
                interaction.Timeout();
                expired.Add(interaction.RequestQn);
            }
            foreach (var qn in expired)
            {
                _items.Remove(qn);
                foreach (var alias in _dataAliases.Where(x => x.Value == qn).Select(x => x.Key).ToArray())
                    _dataAliases.Remove(alias);
            }
        }
        return expired;
    }

    public void Remove(string qn)
    {
        lock (_items)
        {
            if (_items.Remove(qn))
            {
                foreach (var alias in _dataAliases.Where(x => x.Value == qn).Select(x => x.Key).ToArray())
                    _dataAliases.Remove(alias);
            }
        }
    }
}
