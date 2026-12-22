# Engineering Metrics

[![CI](https://github.com/bobdigi80/engineering-metrics/actions/workflows/ci.yml/badge.svg)](https://github.com/bobdigi80/engineering-metrics/actions/workflows/ci.yml)

A small serverless service that measures how quickly pull requests get reviewed and merged in public GitHub repositories, and publishes the results as JSON for [ianpotts.dev](https://ianpotts.dev).

As an engineering manager I cut my team's PR review turnaround by about 20%. This is the kind of tool I would want for measuring that: small, cheap to run, tested, and honest about its trade-offs.

## What it measures

For pull requests merged in the last 30 days, per repository:

| Metric | Definition |
|---|---|
| Time to first review | PR opened → first submitted review by someone other than the author. Median and p90. |
| Review-to-merge time | First review by someone other than the author → merged. Median and p90. PRs reviewed only after merging are excluded. |
| Cycle time | PR opened → merged. Median and p90. |
| PR size | Lines added + deleted. Median. |
| Reviewed share | Fraction of merged PRs that had at least one review before or after merging. |

Bot-authored PRs (e.g. Dependabot) are excluded, and bot reviews don't count as a first review, because both skew the numbers. Percentiles use linear interpolation (the same as Excel's `PERCENTILE.INC`). Times are in hours rounded to 1 decimal place. Median PR size is a whole number of lines, and reviewed share is rounded to 2 decimal places. Time-to-first-review values use only PRs with a first review; review-to-merge values use only PRs reviewed before merging. Cycle time and size use every merged PR in the window. If no PR merged in the window, `mergedPullRequests` is `0` and every other value is `null`; if PRs merged but none was reviewed, review times are `null`.

## Architecture

```mermaid
flowchart LR
  EB[EventBridge<br/>daily 05:00 UTC] --> C[Collector Lambda<br/>.NET 10, ARM64]
  C -->|GraphQL| GH[GitHub API]
  C -->|token| SSM[SSM Parameter<br/>SecureString]
  C -->|write| DB[(DynamoDB<br/>on-demand)]
  V[Portfolio visitor] -->|GET, CORS| U[Function URL]
  U --> A[API Lambda<br/>.NET 10, ARM64]
  A -->|query LATEST| DB
```

Decisions and the alternatives considered are in [`docs/adr`](docs/adr):

1. [Record architecture decisions](docs/adr/0001-record-architecture-decisions.md)
2. [Serverless: Lambda and DynamoDB](docs/adr/0002-serverless-lambda-and-dynamodb.md)
3. [Use the GitHub GraphQL API](docs/adr/0003-github-graphql-api.md)
4. [Lambda Function URL instead of API Gateway](docs/adr/0004-function-url-instead-of-api-gateway.md)
5. [Cost guardrails and keyless deploys](docs/adr/0005-guardrails-oidc-and-budget.md)

## Project layout

```
src/
  EngineeringMetrics.Core        Domain: pull request model, metrics calculation, store interfaces. No AWS dependencies.
  EngineeringMetrics.Storage     DynamoDB implementation of the store.
  EngineeringMetrics.Collector   Scheduled Lambda: GitHub GraphQL client, collection run.
  EngineeringMetrics.Api         Function URL Lambda: serves the latest snapshots.
infra/
  EngineeringMetrics.Infra       AWS CDK app in C#: application stack and guardrails stack.
tests/
  EngineeringMetrics.Tests       xUnit tests for the calculator, GitHub mapping, collector and API.
docs/adr/                        Architecture decision records.
```

The Lambda entry points (`Function.cs`) only read configuration and wire dependencies together. Everything else takes its dependencies through constructors, so it is tested without AWS or the network.

## API

`GET /` (or `/metrics`) returns the latest snapshot for each repository (example values):

```json
{
  "repositories": [
    {
      "repository": "microsoft/aspire",
      "generatedAt": "2026-11-15T05:00:02+00:00",
      "windowDays": 30,
      "mergedPullRequests": 48,
      "medianHoursToFirstReview": 3.2,
      "p90HoursToFirstReview": 27.5,
      "medianCycleTimeHours": 21.4,
      "p90CycleTimeHours": 140.8,
      "medianSize": 86,
      "reviewedShare": 0.96,
      "medianHoursReviewToMerge": 18.2,
      "p90HoursReviewToMerge": 124.6
    }
  ]
}
```

`GET /history?repository=owner/name` returns up to 90 days of daily snapshots for one repository, oldest first, as `{ "repository": "...", "snapshots": [ ... ] }` with the same fields. For a repository that the service does not track, it returns `200` with an empty `snapshots` list.

| Request | Status | Body |
|---|---|---|
| Non-GET request | 405 | `{ "error": "Method not allowed" }` |
| Any path other than `/`, `/metrics` and `/history` | 404 | `{ "error": "Not found" }` |
| `/history` with missing, blank, or over-140-character repository | 400 | `{ "error": "Pass ?repository=owner/name" }` |

Successful responses send `Cache-Control: public, max-age=3600`. Errors send `Cache-Control: no-store`. Every response sends `Vary: Origin`, so a browser that cached a direct visit does not reuse that copy for a cross-origin fetch. CORS preflight is answered by the Function URL itself.

## Running locally

Requires the .NET 10 SDK and Node.js 22+.

```
dotnet test
```

To check the infrastructure without deploying:

```
dotnet publish src/EngineeringMetrics.Collector -c Release -o artifacts/collector
dotnet publish src/EngineeringMetrics.Api -c Release -o artifacts/api
npm ci
npx cdk synth
```

## Configuration

The service is configured via `cdk.json` context, command-line options passed as `-c key=value` on `cdk deploy`, and Lambda environment variables set automatically by the CDK stack, so you do not set them by hand.

| Setting | Set in | What it does | Default or example |
|---|---|---|---|
| `repositories` | `cdk.json` | Comma-separated list of GitHub repositories to measure. | `aws/aws-lambda-dotnet,microsoft/aspire,App-vNext/Polly` |
| `allowedOrigins` | `cdk.json` | Comma-separated origins permitted by CORS on the API Function URL. | `https://ianpotts.dev,https://www.ianpotts.dev,http://localhost:8000` |
| `githubRepository` | `cdk.json` | GitHub repository containing the service workflow, used for OIDC trust. | `bobdigi80/engineering-metrics` |
| `githubOidcSubjectPrefix` | `cdk.json` | OIDC subject prefix for the GitHub Actions deploy role trust. | `repo:bobdigi80@5314851/engineering-metrics@1459277097` |
| `budgetEmail` | Command line | Email address for cost budget alerts; passing this synthesises the guardrails stack. | `you@example.com` (never committed) |
| `createOidcProvider` | Command line | Whether to create an IAM OIDC provider for GitHub Actions. | `true` (set to `false` if already present) |
| `TABLE_NAME` | Lambda environment | Name of the DynamoDB table storing metrics snapshots. | Set by CDK |
| `REPOSITORIES` | Lambda environment | Comma-separated list of repositories measured by the collector. | Set from `repositories` |
| `GITHUB_TOKEN_PARAMETER` | Lambda environment | SSM parameter name storing the GitHub personal access token. | `/engineering-metrics/github-token` |
| `WINDOW_DAYS` | Lambda environment | Number of days of pull request history to collect. | `30` |

## Deploying

### One-time setup

1. **Bootstrap CDK** in your account and region: `npx cdk bootstrap`
2. **Store a GitHub token.** Create a fine-grained personal access token with read-only access to public repositories and note the token's expiry date (`GitHubTokenRejected` fires once it expires), then:
   ```
   aws ssm put-parameter --name /engineering-metrics/github-token --type SecureString --value <token>
   ```
3. **Deploy the guardrails** (budget alert and the GitHub Actions deploy role). The email is passed on the command line so it is never committed:
   ```
   npx cdk deploy EngineeringMetricsGuardrails -c budgetEmail=you@example.com
   ```
   If the account already has a GitHub OIDC provider, add `-c createOidcProvider=false`.

   The deploy role only trusts this repository's `main` branch. If you fork this, set `githubRepository` and `githubOidcSubjectPrefix` in `cdk.json`; the prefix is the `sub_claim_prefix` from `gh api repos/OWNER/NAME/actions/oidc/customization/sub` (newer repositories use immutable IDs, e.g. `repo:owner@123/name@456`).
4. **Configure GitHub.** In the repository's Settings → Secrets and variables → Actions → Variables, add:
   - `AWS_DEPLOY_ROLE_ARN`: the `DeployRoleArn` output from step 3
   - `AWS_REGION`: e.g. `eu-west-2`

5. **Subscribe to failure alerts** (optional). The application stack has an alarm that fires when a collector run fails. To get it by email, subscribe to the `AlertsTopicArn` stack output and confirm the email AWS sends:
   ```
   aws sns subscribe --topic-arn <AlertsTopicArn> --protocol email --notification-endpoint you@example.com
   ```

### From then on

Every push to `main` runs the build, the tests and `cdk synth`, then deploys the application stack. Pull requests run everything except the deploy.

To deploy by hand: publish both Lambdas (see above), then `npx cdk deploy EngineeringMetrics`.

To change which repositories are measured, edit `repositories` in `cdk.json`.

## Operating it

### Troubleshooting

| Situation | What happens | What to do |
|---|---|---|
| The collector needs to run | It runs daily at 05:00 UTC from an EventBridge rule, with a five-minute timeout and one retry. | Run it by hand if needed; see [Running the collector by hand](#running-the-collector-by-hand). |
| A collector invocation fails | The `CollectorFailed` alarm fires when any collector invocation fails within an hour. A collector run fails if any repository fails, covering bad or expired tokens, renamed repositories, and GitHub outages. | It notifies the SNS topic in the `AlertsTopicArn` output; subscribing is covered in [Deploying, step 5](#one-time-setup). |
| GitHub rejects the collector token | The collector logs `GitHub rejected the token (401)`. `GitHubTokenRejected` fires as well as `CollectorFailed`. | Create a new token and replace the parameter with `aws ssm put-parameter --name /engineering-metrics/github-token --type SecureString --overwrite --value <token>`; no redeploy is needed. |
| The collector or API needs investigation | Both Lambdas log to their own CloudWatch log groups, which are kept for two weeks. | Check the relevant Lambda's log group. |
| You need to find the collector's log group | CloudFormation generates the log group's name. | Run `aws logs describe-log-groups --log-group-name-prefix EngineeringMetrics-CollectorLogs --query "logGroups[].logGroupName" --output text` to print the name. |

### Running the collector by hand

Because CloudFormation generates Lambda function names, first find the collector's function name:

```
aws lambda list-functions --query "Functions[?contains(FunctionName, 'Collector')].FunctionName" --output text
```

Then invoke it by hand (it ignores its input payload):

```
aws lambda invoke --function-name <name> response.json
```

### Stack outputs

The key stack outputs are:
- `ApiUrl`: the Function URL serving the API.
- `TableName`: the DynamoDB table storing metrics snapshots. Because the table only holds data that the next collector run rebuilds, it is safe to delete with the stack.
- `AlertsTopicArn`: the SNS topic for failure alerts.

## Cost

At portfolio traffic, everything is pay-per-use and expected to cost well under $1 a month.

| Item | Cost or limit | Reason |
|---|---|---|
| Lambda requests and compute | Always-free tier | Requests and compute. |
| DynamoDB | On-demand | A few writes a day. |
| Logs | Kept for two weeks | |
| Guardrails stack | $5 monthly budget with email alerts | Use as a backstop. |
| Public API Lambda | Limited to five concurrent executions | Prevent abuse of the URL from running up a bill. |

## License

[MIT](LICENSE)
