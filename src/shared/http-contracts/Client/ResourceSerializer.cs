using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Serialization;

namespace http_contracts.Client
{
    // Reads and writes the resources in the format the client picked. Deterministic
    // and self contained, so both representations can be round tripped in tests.
    public static class ResourceSerializer
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
        };

        public static string MediaType(WarehouseFormat format) => format switch
        {
            WarehouseFormat.Json => "application/json",
            WarehouseFormat.Xml => "application/xml",
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown format"),
        };

        public static byte[] Serialize<T>(T value, WarehouseFormat format)
        {
            ArgumentNullException.ThrowIfNull(value);
            return format switch
            {
                WarehouseFormat.Json => JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions),
                WarehouseFormat.Xml => SerializeXml(value),
                _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown format"),
            };
        }

        public static T Deserialize<T>(byte[] payload, WarehouseFormat format)
        {
            ArgumentNullException.ThrowIfNull(payload);
            return format switch
            {
                WarehouseFormat.Json => DeserializeJson<T>(payload),
                WarehouseFormat.Xml => DeserializeXml<T>(payload),
                _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown format"),
            };
        }

        private static T DeserializeJson<T>(byte[] payload)
        {
            T? value;
            try { value = JsonSerializer.Deserialize<T>(payload, JsonOptions); }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"Malformed JSON reply: {ex.Message}", ex);
            }
            return value ?? throw new InvalidDataException("Empty JSON reply");
        }

        // The runtime type, not T: a body handed over as object still has to be
        // written as the resource it actually is.
        private static byte[] SerializeXml<T>(T value)
        {
            using var buffer = new MemoryStream();
            using var writer = XmlWriter.Create(buffer, new XmlWriterSettings { Encoding = new UTF8Encoding(false) });
            new XmlSerializer(value!.GetType()).Serialize(writer, value);
            writer.Flush();
            return buffer.ToArray();
        }

        private static T DeserializeXml<T>(byte[] payload)
        {
            using var buffer = new MemoryStream(payload);
            try
            {
                return (T?)new XmlSerializer(typeof(T)).Deserialize(buffer)
                    ?? throw new InvalidDataException("Empty XML reply");
            }
            catch (InvalidOperationException ex)
            {
                throw new InvalidDataException($"Malformed XML reply: {ex.Message}", ex);
            }
        }
    }
}
