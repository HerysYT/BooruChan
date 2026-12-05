using System;
using System.Linq;

namespace KinoshitaProductions.BooruNav.Boorus;

public static class DapiCredentials
{
    public static bool TryParse(string input, out string userId, out string apiKey)
    {
        userId = apiKey = "";
        string? parsedId = null;
        string? parsedKey = null;
        var query = input.Trim();
        if (query.StartsWith('?') || query.StartsWith('&'))
            query = query[1..];

        foreach (var parameter in query.Split('&'))
        {
            var separator = parameter.IndexOf('=');
            if (separator < 0 || !TryDecode(parameter[(separator + 1)..], out var value))
                return false;

            switch (parameter[..separator])
            {
                case "user_id" when parsedId is null && value.Length <= 100:
                    parsedId = value;
                    break;
                case "api_key" when parsedKey is null && value.Length <= 300:
                    parsedKey = value;
                    break;
                default:
                    return false;
            }
        }

        if (parsedId is null || parsedKey is null)
            return false;
        userId = parsedId;
        apiKey = parsedKey;
        return true;
    }

    private static bool TryDecode(string encoded, out string value)
    {
        value = "";
        for (var i = 0; i < encoded.Length; i++)
        {
            if (encoded[i] != '%')
                continue;
            if (i + 2 >= encoded.Length || !Uri.IsHexDigit(encoded[i + 1]) || !Uri.IsHexDigit(encoded[i + 2]))
                return false;
            i += 2;
        }

        value = Uri.UnescapeDataString(encoded);
        return value.Length > 0 && !value.Any(char.IsWhiteSpace) && !value.Any(char.IsControl);
    }
}
