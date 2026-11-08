namespace LoadTest
{
    public enum LoadOperation
    {
        ReadPage,
        WriteMessage,
    }

    // One measured request. Succeeded is kept apart from StatusCode because a
    // transport failure has no status code of its own.
    public readonly record struct LoadSample(
        LoadOperation Operation,
        bool Succeeded,
        int StatusCode,
        double Milliseconds);
}
