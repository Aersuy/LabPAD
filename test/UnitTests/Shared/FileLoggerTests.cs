using shared.Logging;

namespace UnitTests.Shared
{
    // The logger is shared by every component, and several of them can write one file:
    // two receivers started with the same name, or the part 1 and 2 clients, which all
    // write the file their compose service names.
    public sealed class FileLoggerTests : IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"logger-test-{Guid.NewGuid():N}.log");

        [Fact]
        public void ALineReachesTheFile()
        {
            new FileLogger(_path).Log("Receiver", "Info", "hello");

            Assert.Contains("[Receiver] [Info] hello", File.ReadAllText(_path));
        }

        [Fact]
        public void EveryLineIsKept()
        {
            var logger = new FileLogger(_path);

            logger.Log("Receiver", "Info", "first");
            logger.Log("Receiver", "Info", "second");

            Assert.Equal(2, File.ReadAllLines(_path).Length);
        }

        // What happens when another process holds the file: the client must keep
        // running, because losing a log line is not worth losing a receiver.
        [Fact]
        public void AFileHeldByAnotherWriterDoesNotTakeTheClientDown()
        {
            var logger = new FileLogger(_path);
            using FileStream held = new(_path, FileMode.Create, FileAccess.Write, FileShare.None);

            logger.Log("Receiver", "Info", "while the file is locked");
        }

        [Fact]
        public void TheLoggerCreatesTheDirectoryItWasGiven()
        {
            string directory = Path.Combine(Path.GetTempPath(), $"logger-dir-{Guid.NewGuid():N}");
            string path = Path.Combine(directory, "receiver-http-alice.log");
            try
            {
                new FileLogger(path).Log("Receiver", "Info", "hello");

                Assert.True(File.Exists(path));
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        public void Dispose()
        {
            try { File.Delete(_path); }
            catch (IOException) { }
        }
    }
}
