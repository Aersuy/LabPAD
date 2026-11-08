namespace DataWarehouse.Infrastructure
{
    // The store could not accept a write. Translated to 503 so the storage node
    // retries the same message id instead of treating the message as rejected.
    public sealed class WarehouseStorageException : Exception
    {
        public WarehouseStorageException(string message, Exception inner) : base(message, inner) { }
    }
}
