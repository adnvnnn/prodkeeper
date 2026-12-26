using System.Text.Json.Nodes;

namespace ProdKeeper;

public partial class MainPage
{
    private string SelectedVaultKind => VaultKind.SelectedIndex < 0 ? "other" : VaultKinds[VaultKind.SelectedIndex];
    private bool IsTemplate => SelectedVaultKind == "template";

    private static (string? User, string? Address, string? Secret) VaultFields(string kind) => kind switch
    {
        "server" => ("SSH username", "Server host or IP", "Password or passphrase"),
        "db" => ("Database username", "Database host or endpoint", "Database password"),
        "web" => ("Username or email", "Sign-in URL", "Password"),
        "api" => (null, "API URL", "API key / token"),
        "template" => (null, "URL", "API key"),
        _ => (null, null, "Secret")
    };

    private static string VaultSecretValue(JsonObject item) =>
        (string?)item["secret"] ?? (string?)item["templateKey"] ?? "";

    private void UpdateVaultFields()
    {
        TemplateFields.IsVisible = IsTemplate;
        var fields = VaultFields(SelectedVaultKind);
        VaultUser.IsVisible = fields.User != null;
        VaultUserCaption.Text = fields.User;
        VaultUrl.IsVisible = fields.Address != null;
        VaultUrlCaption.Text = fields.Address;
        VaultSecretRow.IsVisible = fields.Secret != null;
        VaultSecretCaption.Text = fields.Secret;
    }

    private void ClearTemplateFields()
    {
        TemplateCode.Text = TemplateParameters.Text = "";
    }

    private void FillTemplateFields(JsonObject? entry, JsonObject vault)
    {
        ClearTemplateFields();
        UpdateVaultFields();
        if (!IsTemplate || entry == null) return;
        VaultUrl.Text = (string?)entry["url"] ?? (string?)entry["provider"] ?? "";
        VaultSecret.Text = VaultSecretValue(entry);
        if (!entry.ContainsKey("secret") && !entry.ContainsKey("templateKey") && Field(entry, "tokenId") is { Length: > 0 } id)
        {
            var owner = (VaultOwner.SelectedItem as Choice)?.Id ?? "";
            var token = Records(vault, "entries").FirstOrDefault(t => Field(t, "id") == id &&
                Field(t, "kind") == "api" && (Field(t, "projectId") == "" || Field(t, "projectId") == owner));
            if (token != null)
                VaultSecret.Text = Field(token, "secret");
            else
                WorkspaceStyle.FieldError(VaultSecret, "Previous API key unavailable. Enter it here or save without a key.");
        }
        TemplateCode.Text = Field(entry, "code");
        TemplateParameters.Text = Field(entry, "parameters");
    }

    private void SaveTemplateFields(JsonObject item)
    {
        if (item["templateKey"] is JsonValue previous)
        {
            item["secret"] ??= previous.GetValue<string>();
            item.Remove("templateKey");
        }
        if (IsTemplate)
        {
            item["code"] = TemplateCode.Text?.Trim() ?? "";
            item["parameters"] = TemplateParameters.Text?.Trim() ?? "";
            item.Remove("tokenId");
        }
    }
}
