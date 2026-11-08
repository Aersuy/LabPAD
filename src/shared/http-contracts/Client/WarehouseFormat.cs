namespace http_contracts.Client
{
    // Representation the client asks the warehouse for. The lab requires the client
    // to be able to choose, so it is an explicit part of every request.
    public enum WarehouseFormat
    {
        Json,
        Xml,
    }
}
