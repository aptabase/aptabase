using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace Aptabase.IntegrationTests.Clients;

// Does what a browser and a passkey do together: holds an ES256 key pair and answers the
// WebAuthn options of the server. The properties make it misbehave on purpose.
public class SoftwareAuthenticator
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly byte[] _credentialId = RandomNumberGenerator.GetBytes(32);
    private string? _userHandle;

    public string Origin { get; set; } = "http://localhost:3000";
    public string RpId { get; set; } = "localhost";
    public bool VerifiesUser { get; set; } = true;
    public uint SignCount { get; set; }

    public object Create(JsonElement options)
    {
        _userHandle = options.GetProperty("user").GetProperty("id").GetString();

        var clientData = ClientData("webauthn.create", options);
        var credentialData = new List<byte>();
        credentialData.AddRange(new byte[16]); // AAGUID
        credentialData.AddRange([(byte)(_credentialId.Length >> 8), (byte)_credentialId.Length]);
        credentialData.AddRange(_credentialId);
        credentialData.AddRange(CosePublicKey());
        var authData = AuthenticatorData(0x40, credentialData.ToArray());

        // CBOR: { "fmt": "none", "attStmt": {}, "authData": bytes }
        var attestation = new List<byte> { 0xA3, 0x63 };
        attestation.AddRange("fmt"u8);
        attestation.Add(0x64);
        attestation.AddRange("none"u8);
        attestation.Add(0x67);
        attestation.AddRange("attStmt"u8);
        attestation.Add(0xA0);
        attestation.Add(0x68);
        attestation.AddRange("authData"u8);
        attestation.AddRange([0x59, (byte)(authData.Length >> 8), (byte)authData.Length]);
        attestation.AddRange(authData);

        return Credential(new
        {
            clientDataJSON = Encode(clientData),
            attestationObject = Encode(attestation.ToArray()),
            transports = new[] { "internal" }
        });
    }

    public object Get(JsonElement options)
    {
        var clientData = ClientData("webauthn.get", options);
        var authData = AuthenticatorData(0, []);
        var signature = _key.SignData([.. authData, .. SHA256.HashData(clientData)], HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);

        return Credential(new
        {
            clientDataJSON = Encode(clientData),
            authenticatorData = Encode(authData),
            signature = Encode(signature),
            userHandle = _userHandle
        });
    }

    private object Credential(object response) => new
    {
        id = Encode(_credentialId),
        rawId = Encode(_credentialId),
        type = "public-key",
        clientExtensionResults = new { },
        response
    };

    private byte[] ClientData(string type, JsonElement options) => JsonSerializer.SerializeToUtf8Bytes(new
    {
        type,
        challenge = options.GetProperty("challenge").GetString(),
        origin = Origin,
        crossOrigin = false
    });

    private byte[] AuthenticatorData(byte flags, byte[] credentialData)
    {
        flags |= 0x01; // User present
        if (VerifiesUser)
            flags |= 0x04;

        var count = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(count, SignCount);
        return [.. SHA256.HashData(Encoding.UTF8.GetBytes(RpId)), flags, .. count, .. credentialData];
    }

    // CBOR: { 1: 2 (EC2), 3: -7 (ES256), -1: 1 (P-256), -2: x, -3: y }
    private byte[] CosePublicKey()
    {
        var q = _key.ExportParameters(false).Q;
        return [0xA5, 0x01, 0x02, 0x03, 0x26, 0x20, 0x01, 0x21, 0x58, 0x20, .. q.X!, 0x22, 0x58, 0x20, .. q.Y!];
    }

    private static string Encode(byte[] value) => WebEncoders.Base64UrlEncode(value);
}
