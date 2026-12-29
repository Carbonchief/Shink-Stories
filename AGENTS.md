# Schink Stories

## Scope and approvals

- For inspection, review or check-only requests, leave files and live state unchanged. Keep edits narrow and preserve unrelated work.
- Get explicit user approval before deploying to production, releasing to any public track (including open testing), applying production migrations, changing live data or content, or running destructive database operations.
- Push only when the user explicitly requests a remote update. Check the target branch and [website workflow](.github/workflows/master_schink.yml) first. A push to `main` runs checks. The daily 00:00 UTC schedule (02:00 SAST) can deploy `main` to Azure and apply pending SQL migrations. Manual dispatch defaults to `preflight_only=true`. See [deployment details](docs/automatic-web-deploy.md).
- Use the configured credential stores. Never print secrets, commit credentials or keystores, or paste them into chat.
- Before sending email, confirm the sending account or method with the user. Use published Resend Email Templates for new emails. Do not send inline HTML or text payloads.

## Web and admin

- Preserve the visual style unless a redesign is requested. Use Afrikaans-first public copy and support mobile layouts on every page. Keep technical names, namespaces, slugs and asset names intact even when visible branding uses `Schink`.
- Support Afrikaans and English for all `/admin` copy. Preserve the language toggle and saved preference.
- Use only `/branding/schink-logo-text.png` in the header, without a tagline. Link `Meer oor Ons` to `/meer-oor-ons`. Keep free and paid story discovery under `/luister`. Leave the existing `/gratis` page out of the main navigation.
- Keep the footer background `#222222`, the text logo, [Facebook](https://www.facebook.com/SchinkPublishing) and [Instagram](https://www.instagram.com/schinkpublishing/) icon buttons below it, and the fixed copyright `© 2023 Schink`.
- On the home page, blend `/branding/schink-stories-logo-white.png` above `/branding/Schink_Stories_01.png` and its responsive variants. Preserve the desktop and mobile overlap design (50px visual target). Check the responsive margins and fade in [Home.razor.css](Shink/Components/Pages/Home.razor.css).

### Meer oor Ons

Keep all established [page copy and sections](Shink/Components/Pages/MeerOorOns.razor). Images below are under `/branding/`.

- Keep `Schink_Die_Ware_Wenner_Schink_Stories_600x600.png` as the hero and `Matin-Profile-Photo.webp` above the founder text.
- Keep `Wie ons is` with `Schwella.webp` before `Ons is Martin & Simone`.
- Keep the promise text in `Ons Belofte aan Ouer & Kind`. Center `Panda.webp` below it with rounded corners and the same size as `Schwella.webp`.
- Keep `Wat ouers se` as review cards in this order — Renske (with `Arbeidsterapeut` below her name), Sivonne, Elmarette. Omit double quotation marks from reviews.

## Audio protection

- When changing playback or routing, verify browser markup starts with signed, expiring `/media/audio/{slug}?token=...` URLs. Never expose static audio URLs. Keep direct audio access under `/stories/*` blocked.
- Verify the server checks the token and listener access before redirecting or streaming from a signed, expiring R2 read URL. Prefer direct R2 delivery to minimize server egress. Legacy local files may be served from the server-side `Stories` folder.
- Preserve `audio-stream` rate limiting, no-cache and same-origin protections, player and audio right-click suppression, and `controlslist` restrictions where supported.

## Supabase

- Use only `supabase_shink` for project `btpsoyiyhtfbeznonygn`. The generic Supabase connector can target the wrong project. Use the configured connection directly without routine dashboard sign-in.
- Start database work with a read-only call to `mcp__supabase_shink__list_tables` or `mcp__supabase_shink__execute_sql`. If write access is in doubt, check `select current_user, current_setting('transaction_read_only');` and `select playlist_id from public.story_playlists where false for update;`. The second query checks permissions without changing rows.
- Keep migrations in `Shink/Database/migrations/` and SQL regression tests in `Shink/Database/tests/`. Before applying approved changes, check both deployment histories under `supabase_migrations` — `shink_action_migrations` by filename and `schema_migrations` by version and name.

### Connection recovery on Luan’s Mac

- Check `codex mcp list` and `codex mcp get supabase_shink` for the project ref and bearer variable. In `~/.codex/config.toml`, keep `remote_mcp_client_enabled = true` under `[mcp]`.
- The project token is stored in macOS Keychain under service `SUPABASE_SHINK_PAT`, account `codex`. The login agent `com.codex.supabase-shink-pat` loads it into the environment. If needed, reload with `launchctl kickstart "gui/$(id -u)/com.codex.supabase-shink-pat"`. A read-only token needs the correct provider permissions. Changing the MCP URL alone cannot grant writes.
- Only if the server is missing or misconfigured, restore its project scope and tool groups with the command below. Fully restart Codex after credential or configuration changes, then repeat the connection checks.

```sh
codex mcp add supabase_shink --url 'https://mcp.supabase.com/mcp?project_ref=btpsoyiyhtfbeznonygn&features=database,docs,debugging,development,functions,branching,storage,notebooks,feedback' --bearer-token-env-var SUPABASE_SHINK_PAT
```

## Mobile builds

- Keep the mobile package ID fixed at `com.schink.stories.mobile`. Use `schinkstories://auth/google` in all builds. Keep the server HTTPS callback as the provider bridge to the short-lived mobile token.
- Read `ApplicationDisplayVersion` and `ApplicationVersion` from [Shink.Mobile.csproj](Shink.Mobile/Shink.Mobile.csproj). Check both stores before choosing the next shared build number. Increment it for each new store build and never reuse a number on the same platform. Build iOS and Android sequentially to avoid shared restore conflicts.
- For push-enabled builds set `SchinkPushEnabled=true` in the build environment. Verify Firebase configuration on Android and production APNs entitlements, provisioning and notification extension signing for TestFlight. See [push setup](docs/mobile-push-notifications.md).
- Preserve the Android bottom-bar blur from tester build 1.2 (49), approved on Martin’s Galaxy A73 5G (Android 16, One UI 8.0). Change it only for a documented reason. Compare slow-drag flicker on Luister and scroll frame times against build 49 using [the measurement script](scripts/measure-android-scroll.py).
- Verify signed artifacts, icons and target track or groups before distribution. Never bypass a failed icon or signing check. Use only user-provided tester addresses and get explicit approval for invitations or notifications.

### Huawei-compatible demo APK

- Increment `ApplicationVersion` before producing every shareable APK. Use `scripts/build-mobile-demo-apk.sh` with the same stable release/demo keystore (`$HOME/.android/schink-stories-demo.keystore`).
- Preserve the Huawei P30 Pro configuration — target SDK 35, minimum SDK 21, `android-arm;android-arm64`. Share `artifacts/mobile-demo/schink-stories-mobile-demo-release-v{ApplicationVersion}-huawei.apk`.
- Tell demo clients to install the new APK over the old one instead of uninstalling first so Android retains the account and session.

### Google Play

- Use `admin@prioritybit.co.za` → Schink (developer `8275093652983572360`) → Schink Stories (app `4973766880920266709`). Keep the app free and default language Afrikaans (`af`).
- For non-production releases use **Internal testing** and the existing `Schink Internal Testers` list. Check current membership, release status and availability in Play Console. [Tester opt-in](https://play.google.com/apps/internaltest/4700359835935368853).
- Build with `scripts/build-mobile-play-aab.sh` on macOS or `scripts/build-mobile-play-aab.ps1` on Windows. Use the Play settings in the project file. Verify the bundle signature and manifest. Never upload a default or debug-signed bundle.
- Keep `@mipmap/schink_appicon` and `@mipmap/schink_appicon_round` in the Android manifest. In `Shink.Mobile/Resources/AppIcon/`, keep `schink_appicon_playstore.png` identical to the approved teal `schink_appicon.png` (512×512, under 1 MB).
- The AAB does not update the Default store listing. Check descriptions, feature graphic and genuine phone screenshots before submitting the listing. Verify the teal listing icon before calling a test release complete. Get action-time approval before replacing a draft or live listing icon.

#### Play signing

Google holds the app-signing key. Both development platforms use the shared upload key.

- Keep `schink-stories-play-upload.keystore` under the user’s `.android` directory. The alias and macOS Keychain account are `schink-stories-play-upload`. The Keychain service and Windows Credential Manager target are `Schink Stories Google Play Upload Key`.
- For a new machine, restore the encrypted keystore from the Play account’s My Drive root or `%USERPROFILE%\Documents\Schink\Google Play Signing Backup`. Retrieve the password from that account’s Google Password Manager entry for `https://play.google.com` with the alias as username. Store it in the OS credential store.
- Before uploading from a new machine, verify the upload certificate SHA-256 matches `88:22:D2:69:CF:3E:81:EE:E0:9C:02:B1:EF:64:6F:59:91:AF:03:7C:9A:D5:F0:0C:13:B8:70:8C:F6:89:60:B0`.

### Local install on Luan iPhone 15 Pro

- Confirm the device below is available with `xcrun devicectl list devices` before building. Install in place to preserve app data. Never uninstall to resolve a signing mismatch without explicit approval.
- Use the Schink distribution identity and Ad Hoc profile below. Verify the profile is active, includes the phone’s UDID and supports Associated Domains, In-App Purchase and Sign in with Apple. If missing, download it from the Schink team’s Apple Developer Profiles and install it under `~/Library/MobileDevice/Provisioning Profiles/` by UUID. Do not substitute another team or profile. The default `scripts/install-on-iphone.sh` selects a development identity.
- If generated assets are stale, first run `dotnet clean Shink.Mobile/Shink.Mobile.csproj -f net10.0-ios -c Debug`. Build with the following command and verify the reported profile and app ID `6DP8F4CY29.com.schink.stories.mobile`.

```sh
device=14ED89FE-8F9D-5A68-ABFF-2E70A158253C
app=Shink.Mobile/bin/Debug/net10.0-ios/ios-arm64/Shink.Mobile.app
dotnet build Shink.Mobile/Shink.Mobile.csproj -f net10.0-ios -c Debug \
  -p:RuntimeIdentifier=ios-arm64 -p:ValidateXcodeVersion=false \
  -p:CodesignKey='Apple Distribution: SCHINK PTY. LTD. (6DP8F4CY29)' \
  -p:CodesignTeam=6DP8F4CY29 -p:CodesignProvision='Schink Stories Luan iPhone Ad Hoc'
```

If `com.apple.FinderInfo` is the only signing failure, use this fallback to re-sign a clean copy with the profile entitlements. Skip this block on a successful build.

```sh
profile="$HOME/Library/MobileDevice/Provisioning Profiles/7d39586b-c4e9-4103-a515-312e5836f379.mobileprovision"
work=$(mktemp -d)
security cms -D -i "$profile" -o "$work/profile.plist"
plutil -extract Entitlements xml1 -o "$work/entitlements.plist" "$work/profile.plist"
ditto --norsrc --noextattr "$app" "$work/Shink.Mobile.app"
app="$work/Shink.Mobile.app"
codesign --force --sign 3BA3C923A0ADEE31AA773C128A28C2ED62D0F7D5 --entitlements "$work/entitlements.plist" --timestamp=none "$app"
codesign --verify --deep --strict "$app"
```

Before installing, verify the application and team IDs, `get-task-allow=false`, keychain groups, Associated Domains and Sign in with Apple. Check installation and launch separately. Finish with a normal launch because ending a console session stops the app.

```sh
xcrun devicectl device install app --device "$device" "$app"
xcrun devicectl device info apps --device "$device"
xcrun devicectl device process launch --device "$device" com.schink.stories.mobile
```

### TestFlight

1. Build the signed Release `ios-arm64` archive with `scripts/build-mobile-testflight-archive.sh`. It uses a metadata-clean temporary workspace. Verify the archive and IPA identity, Schink team, version, build, architecture, icon, entitlements and signatures. Preserve signing assets if troubleshooting generated files.
2. Use Xcode Organizer → Distribute App → App Store Connect → Distribute. Wait for upload confirmation. Avoid Transporter, API keys and `xcrun altool` as default upload paths. Handle Apple password prompts only in visible provider UI.
3. Wait for `Build Uploads` to show `Complete` and verify the build under the current display version. Complete export compliance before adding testers. Select `None of the algorithms mentioned above` only if the current source and build confirm no custom or non-Apple encryption.
4. For tester distribution, check build status and tester counts, then attach the build to `Schink Team` (internal) and `Public` (external). Fill in `What to Test`, align automatic notifications with user approval and submit for beta review if required.
5. Only after the replacement is active in the required groups, expire the previous build and verify both states. Report the local archive, upload, processing, compliance, beta review, tester availability and production App Review or release separately.

## Verification

Run the narrowest relevant checks and report the changes, evidence and limitations. If authentication blocks browser verification, use focused tests, source assertions or compiled scoped CSS. Distinguish local results from deployed behavior and physical-device verification.
