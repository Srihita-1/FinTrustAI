# FinTrustAI

## Run locally (Windows)

1. Install the .NET 8 SDK.
2. Open a terminal in `src\FinTrust.Api`.
3. Run:

   ```powershell
   dotnet restore
   dotnet build
   dotnet run
   ```

4. Open the local URL printed by `dotnet run`.

The project is configured to store uploaded KYC files locally by default in
`src\FinTrust.Api\uploads`. The SQLite database is
`src\FinTrust.Api\fintrust.db`.

## KYC document viewing changes

- Explicitly maps `BankingApplication.Documents` to `KycDocument.ApplicationId`.
- Loads applications and their documents in separate database queries so the
  customer and agent application lists consistently include document metadata.
- Keeps the authenticated document endpoint: customers can open documents
  belonging to their own applications, and agents can open documents in the
  review queue.
- Hardens local storage-key path validation and supports both the existing
  `Storage:*` settings and the project's `AWS:*` S3 settings.
- Preserves the existing SQLite database and uploaded files in this archive.

## Storage configuration

Local storage is the default. To use S3, set `AWS:UseS3` to `true`, provide
`AWS:S3Bucket`, and set `AWS:Region` in `appsettings.json` (or use the
`Storage:Bucket` and `Storage:Region` settings). Ensure AWS credentials are
available through the standard AWS SDK credential chain.

Do not commit real credentials or production KYC documents to source control.
