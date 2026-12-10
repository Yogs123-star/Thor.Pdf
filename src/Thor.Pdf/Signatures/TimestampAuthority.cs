// Copyright (c) 2026 Thor.Pdf contributors
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Formats.Asn1;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace Thor.Pdf.Signatures;

/// <summary>
/// RFC 3161 time stamps: the request for a signature value, the token out of the authority's response, and the time
/// and imprint of a token.
/// </summary>
internal static class TimestampAuthority
{
    private const string Sha256Oid = "2.16.840.1.101.3.4.2.1";
    private const string TstInfoOid = "1.2.840.113549.1.9.16.1.4";

    private static readonly Asn1Tag Context0 = new(TagClass.ContextSpecific, 0, isConstructed: true);

    /// <summary>
    /// The DER time stamp token (a CMS ContentInfo) that <paramref name="options"/>' authority gives for
    /// <paramref name="signature"/>, checked to stamp that signature with the nonce sent.
    /// </summary>
    /// <exception cref="PdfException">The authority cannot be reached, refuses, or answers with a token for something else.</exception>
    public static byte[] Stamp(byte[] signature, PdfSignatureOptions options)
    {
        var imprint = SHA256.HashData(signature);
        var nonce = RandomNumberGenerator.GetBytes(8);
        nonce[0] &= 0x7F; // A positive INTEGER.
        nonce[0] |= 0x01; // Without a leading zero byte, so it is written as given.
        var request = new AsnWriter(AsnEncodingRules.DER);
        using (request.PushSequence())
        {
            request.WriteInteger(1);
            using (request.PushSequence())
            {
                using (request.PushSequence())
                {
                    request.WriteObjectIdentifier(Sha256Oid);
                }

                request.WriteOctetString(imprint);
            }

            request.WriteIntegerUnsigned(nonce);
            request.WriteBoolean(true); // certReq: the authority's certificate goes in the token.
        }

        var response = options.TimestampTransport is { } transport ? transport(request.Encode()) : Post(request.Encode(), options);
        try
        {
            var token = Token(response);
            var (stampedImprint, stampedNonce, _) = Read(token);
            if (!stampedImprint.AsSpan().SequenceEqual(imprint) || stampedNonce is null || !stampedNonce.AsSpan().SequenceEqual(nonce))
            {
                throw new PdfException("The time stamp authority stamped something else than the signature sent.");
            }

            return token;
        }
        catch (Exception e) when (e is AsnContentException or CryptographicException)
        {
            throw new PdfException("The time stamp authority's answer cannot be read.", e);
        }
    }

    /// <summary>
    /// The message imprint, nonce and time of a time stamp token. Only SHA-256 imprints are read; another gives an
    /// empty imprint.
    /// </summary>
    public static (byte[] Imprint, byte[]? Nonce, DateTimeOffset Time) Read(ReadOnlyMemory<byte> token)
    {
        var signedData = new AsnReader(token, AsnEncodingRules.BER).ReadSequence();
        signedData.ReadObjectIdentifier();
        var content = signedData.ReadSequence(Context0).ReadSequence();
        content.ReadInteger();
        content.ReadSetOf();
        var encapsulated = content.ReadSequence();
        if (encapsulated.ReadObjectIdentifier() != TstInfoOid)
        {
            throw new AsnContentException("The token holds no TSTInfo.");
        }

        var info = new AsnReader(encapsulated.ReadSequence(Context0).ReadOctetString(), AsnEncodingRules.BER).ReadSequence();
        info.ReadInteger();
        info.ReadObjectIdentifier(); // Policy.
        var messageImprint = info.ReadSequence();
        var algorithm = messageImprint.ReadSequence().ReadObjectIdentifier();
        var imprint = messageImprint.ReadOctetString();
        info.ReadInteger(); // Serial number.
        var time = info.ReadGeneralizedTime();
        byte[]? nonce = null;
        while (info.HasData)
        {
            var tag = info.PeekTag();
            if (tag == Asn1Tag.Integer)
            {
                nonce = info.ReadIntegerBytes().ToArray();
            }
            else
            {
                info.ReadEncodedValue(); // Accuracy, ordering, TSA name, extensions.
            }
        }

        return (algorithm == Sha256Oid ? imprint : [], nonce, time);
    }

    /// <summary>The token of a TimeStampResp whose status grants it (0 or 1).</summary>
    private static byte[] Token(byte[] response)
    {
        var reader = new AsnReader(response, AsnEncodingRules.BER).ReadSequence();
        var status = reader.ReadSequence();
        if (!status.TryReadInt32(out var granted) || granted is not (0 or 1) || !reader.HasData)
        {
            throw new PdfException($"The time stamp authority refused the request (status {granted}).");
        }

        return reader.ReadEncodedValue().ToArray();
    }

    private static byte[] Post(byte[] request, PdfSignatureOptions options)
    {
        try
        {
            using var client = new HttpClient { Timeout = options.TimestampTimeout };
            using var content = new ByteArrayContent(request);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/timestamp-query");
            using var message = new HttpRequestMessage(HttpMethod.Post, options.TimestampServer) { Content = content };
            using var answer = client.Send(message);
            answer.EnsureSuccessStatusCode();
            using var body = answer.Content.ReadAsStream();
            using var buffer = new MemoryStream();
            body.CopyTo(buffer);
            return buffer.ToArray();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            throw new PdfException($"The time stamp authority {options.TimestampServer} cannot be reached: {e.Message}", e);
        }
    }
}
