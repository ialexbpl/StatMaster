using System.Buffers.Binary;

namespace StatMaster.Protocol;


/// [2 bajty Type][4 bajty PayloadLength][Payload...].

public static class FrameCodec
{
    // Rozmiar headera: 2 bajty typu + 4 bajty dlugosci payloadu.
    public const int HeaderSize = 6; //header

    // Bezpieczny limit payloadu (1 MB), zeby nie czytac/nie wysylac absurdalnie duzych danych.
    public const int MaxPayloadBytes = 1024 * 1024; // ochrona przed atakiem dos oom

    public static async Task SendFrameAsync(
        Stream stream,                // Strumien wyjsciowy (NetworkStream/SslStream).
        MessageType type,             // Typ wiadomosci zapisywany do naglowka.
        byte[] payload,               // Dane wiadomosci (moga byc puste).
        CancellationToken cancellationToken = default) // Pozwala przerwac operacje I/O.
    {
        // Obrona przed null-em przekazanym zamiast strumienia.
        if (stream is null) throw new ArgumentNullException(nameof(stream)); //jesli stream jest null to rzucamy exception z argumentem nameof(stream)
        
        //jesli payload jest null to traktujemy go jako pusty payload
        payload ??= Array.Empty<byte>();//czyli pusta tablica bajtow

        // Walidacja 
        if (payload.Length > MaxPayloadBytes)
        {
            throw new InvalidOperationException(
                $"Payload is too large: {payload.Length} bytes.");
        }

        // Naglowek zawsze ma 6 bajtow: [Type 2B][Length 4B]. Na poczatku same zera.
        byte[] header = new byte[HeaderSize];

        // Bajty 0-1: MessageType jako ushort LE.
        // AskForMetric = 2 -> na drucie 02 00 (nie 00 02). LE = najpierw mlodszy bajt.
        // Write*LittleEndian zapisuje tak samo na i na BE, odbiorca zawsze czyta LE.
        //02 00
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0, 2), (ushort)type);

        // Bajty 2-5: ile bajtow payloadu leci po naglowku (uint LE), nie "bajty 2 i 4".
        // AsSpan(2, 4) = start index 2, dlugosc 4. Przy kluczu "os" (2 znaki UTF-8) -> 02 00 00 00.
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(2, 4), (uint)payload.Length);

        // Najpierw zawsze wysylamy naglowek.
        await stream.WriteAsync(header, cancellationToken);

        // Potem wysylamy payload tylko wtedy, gdy ma jakas zawartosc (jesli nie ma to nie wysylamy)
        if (payload.Length > 0)
        {    //WRITE ASYNC TO WRITE THE PAYLOAD TO THE STREAM CZYDLI DO KABLA 
        //WRITE ASYNC TO WBUDOWANA METODA DO ZAPISYWANIA BAJTOW DO STRUMIENIA
            await stream.WriteAsync(payload, cancellationToken);
        }
    }

    public static async Task<ProtocolFrame> ReceiveFrameAsync(
        Stream stream,                                // Strumien wejsciowy.
        CancellationToken cancellationToken = default) // Pozwala przerwac oczekiwanie na dane.
    {
        // Obrona przed null-em przekazanym zamiast strumienia.
        if (stream is null) throw new ArgumentNullException(nameof(stream));

        // Bufor na naglowek (dokladnie 6 bajtow).
        byte[] header = new byte[HeaderSize];

        // Czytamy dokladnie 6 bajtow naglowka.
        await FillBufferAsync(stream, header, cancellationToken);

        // Odczyt typu wiadomosci z bajtow 0..1.
        ushort messageType = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(0, 2));

        // Odczyt dlugosci payloadu z bajtow 2..5.
        uint payloadLength = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(2, 4));

        // Walidacja limitu po stronie odbiorcy (ochrona przed zlym/atakujacym nadawca).
        if (payloadLength > MaxPayloadBytes)
        {
            throw new InvalidOperationException(
                $"Payload length exceeds limit: {payloadLength} bytes.");
        }

        // Tworzymy bufor dokladnie na tyle bajtow, ile zapowiada naglowek.
        byte[] payload = new byte[payloadLength];

        // Jesli payload nie jest pusty, dociagamy wszystkie bajty.
        if (payloadLength > 0)
        {
            await FillBufferAsync(stream, payload, cancellationToken);
        }

        // Zamieniamy surowy typ (ushort) na enum i zwracamy gotowa ramke.
        return new ProtocolFrame((MessageType)messageType, payload);
    }

    private static async Task FillBufferAsync(
        Stream stream,                 // Zrodlo danych.
        byte[] buffer,                 // Bufor, ktory musi byc wypelniony w 100%.
        CancellationToken cancellationToken) // Przerwanie operacji.
    {
        // Offset NA START BUFORA
        int offset = 0;

        // Petla dziala dopoki nie wypelnimy calego bufora.
        while (offset < buffer.Length) //JESLI MNIEJSZY OD  ROZMIARU BUFORWA
        {
            // Czytamy 
            int read = await stream.ReadAsync(
                
                buffer.AsMemory(offset, buffer.Length - offset),//Pozwala na czytanie do wycinka bufora 
                //bez kopiowania danych i bez alokowania nowej pamięci w RAM.

                cancellationToken);

            // ReadAsync == 0 .NET zwrot 0 z metody ReadAsync oznacza tylko jedno: 
            // druga strona zamknęła połączenie (EOF - End Of File / Socket Gracefully Closed)
            if (read == 0)
            {
                throw new EndOfStreamException(
                    "Stream closed before frame was fully read.");
            }

            // Przesuwamy offset o liczbe faktycznie odczytanych bajtow.
            offset += read;
        }
    }
}

//02 00 | 02 00 00 00 | 6F 73
//type    length=2      "os.HOSTNAME WAHTEVER"