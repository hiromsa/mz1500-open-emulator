namespace Mz1500.Core.State;

internal static class BinaryReaderExtensions
{
    public static void ReadExactly(this BinaryReader reader, byte[] buffer)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = reader.Read(buffer, offset, buffer.Length - offset);
            if (read == 0)
            {
                throw new EndOfStreamException("Unexpected end of stream while reading state.");
            }

            offset += read;
        }
    }
}
