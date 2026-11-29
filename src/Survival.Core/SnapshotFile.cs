using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;

namespace TarkovSurvival
{
    internal static class SnapshotFile<T> where T : class
    {
        internal static T Read(string file)
        {
            using (var input = File.OpenRead(file))
            {
                var envelope = Deserialize<Envelope>(input);
                if (envelope == null || envelope.Payload == null)
                    throw new InvalidDataException("The save payload is missing.");
                byte[] bytes;
                try
                {
                    bytes = Convert.FromBase64String(envelope.Payload);
                }
                catch (FormatException exception)
                {
                    throw new InvalidDataException("The save payload encoding is invalid.", exception);
                }
                if (envelope.Checksum != Digest(bytes))
                    throw new InvalidDataException("The save checksum failed.");

                using (var payload = new MemoryStream(bytes, writable: false))
                {
                    var current = Deserialize<T>(payload);
                    if (current == null)
                        throw new InvalidDataException("The save payload is missing.");
                    return current;
                }
            }
        }

        internal static void Write(string path, T current, string previousPath)
        {
            var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var payload = new MemoryStream())
                {
                    Serializer<T>().WriteObject(payload, current);
                    byte[] bytes = payload.ToArray();
                    using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        Serializer<Envelope>().WriteObject(stream, new Envelope
                        {
                            Payload = Convert.ToBase64String(bytes),
                            Checksum = Digest(bytes)
                        });
                        stream.Flush(flushToDisk: true);
                    }
                }

                if (File.Exists(path))
                    File.Replace(tempPath, path, previousPath);
                else
                    File.Move(tempPath, path);
            }
            finally
            {
                // Temporary-file cleanup must never change the outcome of an atomic publication.
                try { File.Delete(tempPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static TValue Deserialize<TValue>(Stream input)
        {
            try
            {
                return (TValue)Serializer<TValue>().ReadObject(input);
            }
            catch (SerializationException exception)
            {
                throw new InvalidDataException("The save could not be decoded.", exception);
            }
        }

        private static DataContractJsonSerializer Serializer<TValue>()
        {
            return new DataContractJsonSerializer(typeof(TValue), new DataContractJsonSerializerSettings
            {
                MaxItemsInObjectGraph = int.MaxValue,
                UseSimpleDictionaryFormat = true
            });
        }

        private static string Digest(byte[] input)
        {
            using (var sha = SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(input));
        }

        [DataContract]
        private sealed class Envelope
        {
            [DataMember(IsRequired = true)] public string Payload { get; set; }
            [DataMember(IsRequired = true)] public string Checksum { get; set; }
        }
    }
}
