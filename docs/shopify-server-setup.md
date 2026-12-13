# Connect Shopify to the TitusBooks server

Use this guide for **one USD store per TitusBooks company** when Shopify Payments deposits into **Shopify Balance**. Check the payout destination in Shopify first. If payouts go directly to a checking account, stop here. This workflow records the deposit in Shopify Balance.

You will need access to the Shopify organization that owns the store, permission to create and install an app, and administrator access to the TitusBooks API server. The server steps assume the [Linux systemd service](../deploy/systemd/titusbooks-api.service) is already running. For a new server, start with [Server Publish](../README.md#server-publish).

**If you only need CSV imports**, skip the connection steps. Create the missing accounts in step 1 and follow the [settlement worksheet instructions](../README.md#shopify-payments-and-shopify-balance).

## 1. Identify the company in TitusBooks

1. In the desktop app, select the company that owns the store.
2. Open **Imports > Shopify**. If prompted, choose **Create missing accounts**. This adds bookkeeping accounts without importing payouts.
3. Expand **How to connect your store**. Copy the company ID between the double underscores. For example, in `Shopify__12345678-1234-1234-1234-123456789012__Domain`, copy only `12345678-1234-1234-1234-123456789012`. Keep the hyphens.
4. In Shopify admin, open **Settings > Domains** and find the store's `myshopify.com` domain. Use a value like `example-shop.myshopify.com` without `https://`, a path or a trailing slash.

## 2. Create a read-only Shopify app

1. Sign in to the [Shopify Dev Dashboard](https://dev.shopify.com/) and select the **same organization that owns the store**. The [client credentials grant](https://shopify.dev/docs/apps/build/authentication-authorization/client-credentials-grant) requires this.
2. Choose **Apps > Create app > Start from Dev Dashboard**. Name it `TitusBooks` and choose **Create**.
3. Open **Versions** and create a version. For **App URL**, use `https://shopify.dev/apps/default-app-home`. Leave the redirect URLs empty. TitusBooks makes outbound HTTPS requests. You do not need to publish your API or set up a webhook.
4. In **Access**, select these required [Admin API scopes](https://shopify.dev/docs/api/usage/access-scopes).

   | Scope | What TitusBooks reads |
   | --- | --- |
   | `read_shopify_payments_accounts` | Shopify Payments account |
   | `read_shopify_payments_payouts` | Payouts, fees and balance transactions |
   | `read_orders` | Related orders, refunds and tax details |

5. For orders older than 60 days, request approval for `read_all_orders` in addition to `read_orders`. For regional tax estimates, ensure the app can read the country and province codes on shipping and billing addresses. No write permissions are needed.
6. Choose **Release**. On the app overview, choose **Install app**, select the correct store, review the permissions and choose **Install**.
7. In the Dev Dashboard, open the app's **Settings > Credentials**. Locate the **Client ID** and **Secret**. Keep this page available for step 4. TitusBooks exchanges them for a temporary token when connecting.

See [Shopify's app creation guide](https://shopify.dev/docs/apps/build/dev-dashboard/create-apps-using-dev-dashboard) for screenshots of versioning and installation.

## 3. Locate the API service's configuration directory

Run the following on the **API server**. Check that the service runs as `titusbooks` and is active.

```bash
sudo systemctl show titusbooks-api --property=User,ActiveState,ProtectHome
getent passwd titusbooks | cut -d: -f6
```

The API reads `~/.config/titusbooks/shopify.json` under its own service account. The supplied service uses `ProtectHome=true`, which hides directories under `/home` and `/root`. Also, systemd can reject the hyphens in the company's environment variable names. Use the JSON file for this installation.

If the service already has an accessible home such as `/var/lib/titusbooks`, use it and skip the drop-in below. If it has no usable home, run these commands to give the service a private directory without disabling home protection.

```bash
sudo install -d -o titusbooks -g titusbooks -m 0700 /var/lib/titusbooks
sudo systemctl edit titusbooks-api
```

Add the following above the editor's discard marker, preserving any existing overrides. Save and exit.

```ini
[Service]
Environment=HOME=/var/lib/titusbooks
```

This changes the service's home on its next restart. If you already use a custom service home, keep it and substitute its path below. Check for a conflicting `HOME` setting in the service's environment file. Keep the API on a trusted network. The desktop API does not authenticate individual users.

## 4. Save the credentials on the server

Use the same server shell for the remaining commands. Set `service_home` to the directory from step 3. If you already have a configuration, keep a private backup before editing. The commands below create the file only if it is missing.

```bash
service_home=/var/lib/titusbooks
config_dir="$service_home/.config/titusbooks"
config_file="$config_dir/shopify.json"
sudo -u titusbooks mkdir -p "$config_dir"
sudo chmod 0700 "$config_dir"
if ! sudo test -e "$config_file"; then
    sudo install -o titusbooks -g titusbooks -m 0600 /dev/null "$config_file"
fi
sudoedit "$config_file"
```

For a new file, paste this example and replace the company ID, domain, client ID and secret. If the file already contains other companies, add the new company inside the existing `Shopify` object.

```json
{
  "Shopify": {
    "12345678-1234-1234-1234-123456789012": {
      "Domain": "example-shop.myshopify.com",
      "ClientId": "REPLACE_WITH_CLIENT_ID",
      "ClientSecret": "REPLACE_WITH_CLIENT_SECRET"
    }
  }
}
```

Keep the secret out of shell commands, chat, screenshots, client settings and Git. If switching from a manually supplied `AccessToken`, remove it for this company from all configuration sources. The API prefers that token when present.

Set permissions and check the file without displaying its contents. Replace the sample ID with the one from step 1. This check requires `jq`.

```bash
company_id=12345678-1234-1234-1234-123456789012
sudo chown titusbooks:titusbooks "$config_file"
sudo chmod 0600 "$config_file"
sudo -u titusbooks jq -e --arg id "$company_id" '
  .Shopify[$id] |
  (.Domain | test("^[a-zA-Z0-9][a-zA-Z0-9-]*[.]myshopify[.]com$")) and
  ([.ClientId, .ClientSecret] | all(type == "string" and length > 0 and (startswith("REPLACE_") | not)))
' "$config_file" >/dev/null && echo "Configuration check passed"
```

Continue only after you see **Configuration check passed**. This checks the file structure. Shopify verifies the credentials in step 6.

## 5. Restart the API

Wait until other users have finished posting or importing. Restarting briefly interrupts desktop connections.

```bash
sudo systemctl daemon-reload
sudo systemctl restart titusbooks-api
sudo systemctl is-active titusbooks-api
```

Expect `active`. If startup fails, check the recent service logs privately with `sudo journalctl -u titusbooks-api -n 50 --no-pager`. Correct the file or restore the previous configuration and restart. Never share raw logs containing credentials or financial data.

## 6. Verify with a preview

1. Return to **Imports > Shopify** in the same company and choose **Refresh setup**. **Store configured** means the server found settings.
2. Choose a week containing a known **paid** payout. Use the UTC date Shopify issued it, which can differ from the order date.
3. Choose **Preview from Shopify**. Compare the payout ID, net amount, fees, refunds and tax with Shopify's payout report. Review **Needs attention** before continuing.
4. **Stop here to test without importing.** Choose **Back to payouts**. A preview does not stage or post transactions.
5. When ready, choose **Add to review inbox > Open Ready to post**. Check only the intended Shopify rows and choose **Post selected**. Later transfers from Shopify Balance into Checking should be recorded as transfers to avoid counting sales twice.

## Troubleshooting

| Symptom | What to check |
| --- | --- |
| CSV import only | Confirm the company ID, service home, file permissions and bare store domain. Restart the API after changes, then choose **Refresh setup**. |
| Shopify sign-in failed | Confirm the app and store belong to the same organization, the app is installed, and the credentials came from that app. |
| Access denied | Check all three read scopes on the released version and approve the updated permissions on the store. Check older order access if needed. |
| No new payouts | Check UTC dates, paid status and the already imported count. Look in **Ready to post** and **Posted** before retrying. |
| Payout held for tax review | Verify who remits the tax in Shopify. Only use the direct web and Buy Button confirmation when your store is responsible for that unassigned tax. Otherwise leave it unchecked. |
| Timeout during import | Check the inbox first, then preview a shorter range. Keep the same payout ID in CSV and API imports. |

To rotate a secret, update the server file, restart the API and repeat the preview. To disconnect, remove only that company's configuration from the server, restart the API and revoke the app's access in Shopify if it is no longer used.
