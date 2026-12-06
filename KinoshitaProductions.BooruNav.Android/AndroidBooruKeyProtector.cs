using System;
using System.Security.Cryptography;
using System.Text;
using Android.Security.Keystore;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;
using KinoshitaProductions.BooruNav.Boorus;
using CipherMode = Javax.Crypto.CipherMode;

namespace KinoshitaProductions.BooruNav.Android;

internal sealed class AndroidBooruKeyProtector : IBooruKeyProtector
{
    private const string Provider = "AndroidKeyStore";
    private const string Alias = "booruchan.api-keys.v1";
    private const string Prefix = "android-v1:";
    private const string Algorithm = "AES/GCM/NoPadding";
    private const int NonceLength = 12;
    private const int TagSizeBits = 128;

    public string Protect(string key)
    {
        using var store = OpenKeyStore();
        try
        {
            using var encryptionKey = store.GetKey(Alias, null) ?? GenerateKey();
            return Encrypt(encryptionKey, key);
        }
        catch (KeyPermanentlyInvalidatedException)
        {
            store.DeleteEntry(Alias);
            using var newKey = GenerateKey();
            return Encrypt(newKey, key);
        }
    }

    public string? Unprotect(string protectedKey)
    {
        if (!protectedKey.StartsWith(Prefix, StringComparison.Ordinal))
            return null;

        byte[] payload;
        try { payload = Convert.FromBase64String(protectedKey[Prefix.Length..]); }
        catch (FormatException) { return null; }
        if (payload.Length <= NonceLength + TagSizeBits / 8)
            return null;

        using var store = OpenKeyStore();
        try
        {
            using var key = store.GetKey(Alias, null);
            if (key is null)
                return null;

            using var parameters = new GCMParameterSpec(TagSizeBits, payload[..NonceLength]);
            using var cipher = Cipher.GetInstance(Algorithm)
                ?? throw new CryptographicException("The Android AES-GCM cipher is unavailable.");
            cipher.Init(CipherMode.DecryptMode, key, parameters);
            var clear = cipher.DoFinal(payload, NonceLength, payload.Length - NonceLength)
                ?? throw new CryptographicException("The Android cipher returned no decrypted data.");
            try { return Encoding.UTF8.GetString(clear); }
            finally { CryptographicOperations.ZeroMemory(clear); }
        }
        catch (AEADBadTagException) { return null; }
        catch (KeyPermanentlyInvalidatedException) { return null; }
    }

    private static KeyStore OpenKeyStore()
    {
        var store = KeyStore.GetInstance(Provider)
            ?? throw new CryptographicException("Android Keystore is unavailable.");
        try
        {
            store.Load(null, null);
            return store;
        }
        catch
        {
            store.Dispose();
            throw;
        }
    }

    private static IKey GenerateKey()
    {
        using var generator = KeyGenerator.GetInstance(KeyProperties.KeyAlgorithmAes, Provider)
            ?? throw new CryptographicException("The Android AES key generator is unavailable.");
        using var builder = new KeyGenParameterSpec.Builder(Alias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt);
        builder.SetBlockModes(KeyProperties.BlockModeGcm);
        builder.SetEncryptionPaddings(KeyProperties.EncryptionPaddingNone);
        builder.SetKeySize(256);
        using var parameters = builder.Build();
        generator.Init(parameters);
        return generator.GenerateKey()
            ?? throw new CryptographicException("Android Keystore returned no encryption key.");
    }

    private static string Encrypt(IKey key, string apiKey)
    {
        using var cipher = Cipher.GetInstance(Algorithm)
            ?? throw new CryptographicException("The Android AES-GCM cipher is unavailable.");
        cipher.Init(CipherMode.EncryptMode, key);
        var nonce = cipher.GetIV();
        if (nonce is not { Length: NonceLength })
            throw new CryptographicException("Unexpected Android Keystore nonce length.");

        var clear = Encoding.UTF8.GetBytes(apiKey);
        try
        {
            var encrypted = cipher.DoFinal(clear)
                ?? throw new CryptographicException("The Android cipher returned no encrypted data.");
            var payload = new byte[NonceLength + encrypted.Length];
            nonce.CopyTo(payload, 0);
            encrypted.CopyTo(payload, NonceLength);
            return Prefix + Convert.ToBase64String(payload);
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }
}
