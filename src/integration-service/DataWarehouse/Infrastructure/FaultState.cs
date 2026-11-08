namespace DataWarehouse.Infrastructure
{
    // Current fault profile of the node. Requests read it concurrently while the admin
    // endpoint replaces it; the settings are immutable and the reference is swapped
    // atomically, so a reader always sees one complete profile.
    public sealed class FaultState
    {
        private FaultSettings _current;

        public FaultState(FaultSettings initial)
        {
            _current = initial;
        }

        public FaultSettings Current => Volatile.Read(ref _current);

        public void Set(FaultSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            Volatile.Write(ref _current, settings);
        }
    }
}
