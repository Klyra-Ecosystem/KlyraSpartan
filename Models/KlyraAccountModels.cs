using System;
using System.Linq;
using Windows.Data.Json;
using Klyra_Remastered.Services;

namespace Klyra_Remastered.Models
{
    public sealed class KlyraApiException : Exception
    {
        public int StatusCode { get; }
        public bool IsUnauthorized => StatusCode == 401;

        public KlyraApiException(string message, int statusCode = 0)
            : base(message)
        {
            StatusCode = statusCode;
        }
    }

    public sealed class KlyraUserProfile
    {
        public string Id { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string RecoveryEmail { get; set; }
        public string AvatarData { get; set; }
        public bool TwoFactorEnabled { get; set; }
        public string LastSyncAt { get; set; }

        public bool HasAvatar => !string.IsNullOrWhiteSpace(AvatarData) && AvatarData.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase);

        public string Initials
        {
            get
            {
                string source = !string.IsNullOrWhiteSpace(DisplayName) ? DisplayName.Trim() : Email?.Trim();
                if (string.IsNullOrEmpty(source)) return "K";

                string[] parts = source.Split(new[] { ' ', '.', '_', '-' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && char.IsLetterOrDigit(parts[0][0]) && char.IsLetterOrDigit(parts[1][0]))
                {
                    return (char.ToUpperInvariant(parts[0][0]).ToString() + char.ToUpperInvariant(parts[1][0])).ToString();
                }

                foreach (char c in source)
                {
                    if (char.IsLetterOrDigit(c))
                    {
                        return char.ToUpperInvariant(c).ToString();
                    }
                }
                return "K";
            }
        }

        public static KlyraUserProfile FromJson(JsonObject obj)
        {
            var u = new KlyraUserProfile();
            if (obj == null) return u;

            if (obj.TryGetValue("id", out var id) && id.ValueType == JsonValueType.String)
                u.Id = id.GetString();
            if (obj.TryGetValue("email", out var em) && em.ValueType == JsonValueType.String)
                u.Email = em.GetString();
            if (obj.TryGetValue("display_name", out var dn) && dn.ValueType == JsonValueType.String)
                u.DisplayName = dn.GetString();
            if (obj.TryGetValue("recovery_email", out var re) && re.ValueType == JsonValueType.String)
                u.RecoveryEmail = re.GetString();
            if (obj.TryGetValue("avatar_data", out var av) && av.ValueType == JsonValueType.String)
                u.AvatarData = av.GetString();
            if (obj.TryGetValue("last_sync_at", out var ls) && ls.ValueType == JsonValueType.String)
                u.LastSyncAt = ls.GetString();

            if (obj.TryGetValue("two_factor_enabled", out var tf))
            {
                if (tf.ValueType == JsonValueType.Boolean)
                    u.TwoFactorEnabled = tf.GetBoolean();
                else if (tf.ValueType == JsonValueType.Number)
                    u.TwoFactorEnabled = ((int)tf.GetNumber()) != 0;
            }

            return u;
        }
    }

    public sealed class KlyraAuthStepResult
    {
        public bool Requires2Fa { get; set; }
        public bool RequiresEmailVerification { get; set; }
        public string TempToken { get; set; }
        public string PendingToken { get; set; }
        public string MaskedEmail { get; set; }
        public string Message { get; set; }
        public KlyraUserProfile User { get; set; }
    }

    public sealed class KlyraSecurityUpdateResult
    {
        public bool Requires2Fa { get; set; }
        public string TempToken { get; set; }
        public string MaskedEmail { get; set; }
        public string Message { get; set; }
        public bool? TwoFactorEnabled { get; set; }
    }

    public sealed class KlyraSyncSnapshot
    {
        public JsonArray FavoritesArray { get; set; } = new JsonArray();
        public JsonArray SetAsideTabsArray { get; set; } = new JsonArray();
        public JsonObject SettingsObject { get; set; } = new JsonObject();
        public string UpdatedAt { get; set; } = string.Empty;
    }

    public sealed class AutofillEntry
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string Phone { get; set; } = string.Empty;
        public string Address { get; set; } = string.Empty;
        public string PostalCode { get; set; } = string.Empty;

        public string PrimaryLabel
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Name)) return Name;
                if (!string.IsNullOrWhiteSpace(Email)) return Email;
                if (!string.IsNullOrWhiteSpace(Address)) return Address;
                if (!string.IsNullOrWhiteSpace(Phone)) return Phone;
                return !string.IsNullOrWhiteSpace(PostalCode) ? PostalCode : L.T("Autofill_SavedEntryFallback");
            }
        }

        public string SecondaryLabel
        {
            get
            {
                var parts = new System.Collections.Generic.List<string>();
                if (!string.IsNullOrWhiteSpace(Email) && Email != PrimaryLabel) parts.Add(Email);
                if (!string.IsNullOrWhiteSpace(Phone) && Phone != PrimaryLabel) parts.Add(Phone);
                if (!string.IsNullOrWhiteSpace(Address) && Address != PrimaryLabel) parts.Add(Address);
                if (!string.IsNullOrWhiteSpace(PostalCode) && PostalCode != PrimaryLabel) parts.Add(PostalCode);
                return parts.Count > 0 ? string.Join(" • ", parts) : L.T("Autofill_SecondaryFallback");
            }
        }

        public bool HasAnyValue =>
            !string.IsNullOrWhiteSpace(Name) ||
            !string.IsNullOrWhiteSpace(Email) ||
            !string.IsNullOrWhiteSpace(Phone) ||
            !string.IsNullOrWhiteSpace(Address) ||
            !string.IsNullOrWhiteSpace(PostalCode);

        public string GetDedupeKey()
        {
            return string.Join("|",
                (Name ?? string.Empty).Trim().ToLowerInvariant(),
                (Email ?? string.Empty).Trim().ToLowerInvariant(),
                (Phone ?? string.Empty).Trim().ToLowerInvariant(),
                (Address ?? string.Empty).Trim().ToLowerInvariant(),
                (PostalCode ?? string.Empty).Trim().ToLowerInvariant());
        }

        public JsonObject ToJson()
        {
            var o = new JsonObject();
            if (!string.IsNullOrWhiteSpace(Id)) o["id"] = JsonValue.CreateStringValue(Id);
            if (!string.IsNullOrWhiteSpace(Name)) o["name"] = JsonValue.CreateStringValue(Name.Trim());
            if (!string.IsNullOrWhiteSpace(Email)) o["email"] = JsonValue.CreateStringValue(Email.Trim());
            if (!string.IsNullOrWhiteSpace(Phone)) o["phone"] = JsonValue.CreateStringValue(Phone.Trim());
            if (!string.IsNullOrWhiteSpace(Address)) o["address"] = JsonValue.CreateStringValue(Address.Trim());
            if (!string.IsNullOrWhiteSpace(PostalCode)) o["postal_code"] = JsonValue.CreateStringValue(PostalCode.Trim());
            return o;
        }

        public static AutofillEntry FromJson(JsonObject o)
        {
            var e = new AutofillEntry();
            if (o == null) return e;

            if (o.TryGetValue("id", out var id) && id.ValueType == JsonValueType.String) e.Id = id.GetString();
            if (o.TryGetValue("name", out var n) && n.ValueType == JsonValueType.String) e.Name = n.GetString();
            if (o.TryGetValue("email", out var em) && em.ValueType == JsonValueType.String) e.Email = em.GetString();
            if (o.TryGetValue("phone", out var ph) && ph.ValueType == JsonValueType.String) e.Phone = ph.GetString();
            if (o.TryGetValue("address", out var ad) && ad.ValueType == JsonValueType.String) e.Address = ad.GetString();
            if (o.TryGetValue("postal_code", out var pc) && pc.ValueType == JsonValueType.String) e.PostalCode = pc.GetString();
            return e;
        }
    }
}

