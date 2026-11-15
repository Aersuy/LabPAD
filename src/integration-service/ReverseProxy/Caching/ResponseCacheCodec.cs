using ReverseProxy.Pipeline;
using System.Text;

namespace ReverseProxy.Caching
{
    // Turns a reply into the bytes the store keeps, and back. Deterministic and with no
    // dependency of its own, so it sits at the bottom of the call stack.
    //
    // A payload written by another version of the proxy, or one that was truncated, is
    // read as a miss: a cached reply is never worth an exception.
    public static class ResponseCacheCodec
    {
        private const byte Version = 1;

        public static byte[] Encode(ProxyResponse response)
        {
            ArgumentNullException.ThrowIfNull(response);
            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer, Encoding.UTF8);
            writer.Write(Version);
            writer.Write(response.StatusCode);
            WriteOptional(writer, response.ContentType);
            writer.Write(response.UpstreamName);
            writer.Write(response.Body.Length);
            writer.Write(response.Body);
            writer.Flush();
            return buffer.ToArray();
        }

        public static ProxyResponse? Decode(byte[]? payload)
        {
            if (payload is null || payload.Length == 0 || payload[0] != Version)
            {
                return null;
            }
            try
            {
                return ReadReply(payload);
            }
            catch (EndOfStreamException)
            {
                return null;
            }
        }

        private static ProxyResponse ReadReply(byte[] payload)
        {
            using var buffer = new MemoryStream(payload, writable: false);
            using var reader = new BinaryReader(buffer, Encoding.UTF8);
            reader.ReadByte();
            return new ProxyResponse
            {
                StatusCode = reader.ReadInt32(),
                ContentType = ReadOptional(reader),
                UpstreamName = reader.ReadString(),
                Body = ReadBody(reader),
            };
        }

        private static byte[] ReadBody(BinaryReader reader)
        {
            int length = reader.ReadInt32();
            if (length < 0)
            {
                throw new EndOfStreamException("The cached body has a negative length");
            }
            byte[] body = reader.ReadBytes(length);
            if (body.Length != length)
            {
                throw new EndOfStreamException("The cached body is shorter than its length says");
            }
            return body;
        }

        private static void WriteOptional(BinaryWriter writer, string? value)
        {
            writer.Write(value is not null);
            if (value is not null)
            {
                writer.Write(value);
            }
        }

        private static string? ReadOptional(BinaryReader reader) =>
            reader.ReadBoolean() ? reader.ReadString() : null;
    }
}
