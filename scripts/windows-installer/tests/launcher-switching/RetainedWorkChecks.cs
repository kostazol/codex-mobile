using System.Text.Json;

internal static class RetainedWorkChecks
{
    private const string Stalled = "00000000-0000-0000-0000-000000000001";
    private const string Active = "00000000-0000-0000-0000-000000000002";
    private const string TerminalTurn = "00000000-0000-0000-0000-000000000003";
    private const string ActiveTurn = "00000000-0000-0000-0000-000000000004";

    internal static async Task RunAsync()
    {
        await VerifyAsync("pass");
        await VerifyAsync("changed-terminal");
        await VerifyAsync("missing-terminal");
        await VerifyAsync("unverified-owner");
        await VerifyAsync("new-active-work");
        await VerifyQuotaFailureAsync("settled", null);
        await VerifyQuotaFailureAsync("changed-turn", "A quota-failed native turn changed during the update check.");
        await VerifyQuotaFailureAsync("changed-status", "A quota-failed native turn changed during the update check.");
        await VerifyQuotaFailureAsync("other-error", "A loaded native thread could not be verified.");
        await VerifyQuotaFailureAsync("pending-input", "A native turn has pending input or another unverified requirement.");
        await VerifyQuotaFailureAsync("ephemeral", "A quota-failed native thread could not be verified.");
        await VerifyQuotaFailureAsync("queued", "A quota-failed native thread has queued or unverified work.");
        await VerifyQuotaFailureAsync("active-goal", "A quota-failed native thread has an active or unverified goal.");
    }

    private static async Task VerifyAsync(string scenario)
    {
        var passes = 0;
        var activeReads = 0;
        var stalledReads = 0;
        var ownershipChecks = 0;
        Task<JsonDocument> Rpc(string method, object parameters)
        {
            var input = JsonSerializer.SerializeToElement(parameters);
            object response;
            switch (method)
            {
                case "thread/loaded/list":
                    response = new { data = new[] { Stalled, Active }, nextCursor = (string?)null };
                    break;
                case "thread/list":
                    Check(input.GetProperty("modelProviders").GetArrayLength() == 0 &&
                        !input.GetProperty("currentAccountOnly").GetBoolean() &&
                        input.GetProperty("useStateDbOnly").GetBoolean() &&
                        input.GetProperty("includedThreadIds").EnumerateArray().Select(id => id.GetString())
                            .SequenceEqual(new[] { Stalled, Active }), "The status query did not bind the exact inventory.");
                    passes++;
                    response = new
                    {
                        data = new[]
                        {
                            new { id = Stalled, status = new { type = passes == 2 && scenario == "new-active-work" ? "active" : "notLoaded" } },
                            new { id = Active, status = new { type = "active" } }
                        },
                        nextCursor = (string?)null
                    };
                    break;
                case "thread/turns/list":
                    Check(input.GetProperty("limit").GetInt32() == 1, "The latest-turn query exceeded its bound.");
                    if (input.GetProperty("threadId").GetString() == Active)
                        response = new { data = new[] { new { id = ActiveTurn, status = "inProgress" } } };
                    else if (scenario == "missing-terminal")
                        response = new { data = Array.Empty<object>() };
                    else if (scenario == "new-active-work" && passes == 2)
                        response = new { data = new[] { new { id = TerminalTurn, status = "inProgress" } } };
                    else
                        response = new { data = new[] { new { id = passes == 2 && scenario == "changed-terminal" ? ActiveTurn : TerminalTurn, status = "completed" } } };
                    break;
                case "thread/read":
                    if (input.GetProperty("threadId").GetString() == Stalled)
                    {
                        stalledReads++;
                        if (scenario != "new-active-work") throw new InvalidDataException("Stalled metadata unavailable.");
                        response = new { thread = new { id = Stalled, status = new { type = "active" } } };
                    }
                    else
                    {
                        activeReads++;
                        response = new { thread = new { id = Active, status = new { type = "active", activeFlags = Array.Empty<object>() } } };
                    }
                    break;
                default:
                    throw new InvalidOperationException("Unexpected retained update RPC.");
            }
            return Task.FromResult(JsonDocument.Parse(JsonSerializer.Serialize(response)));
        }

        Task<string?> Owner(string id, string turn)
        {
            Check(id == Active && turn == ActiveTurn, "Ownership was queried for the wrong thread or turn.");
            ownershipChecks++;
            return Task.FromResult<string?>(scenario == "unverified-owner" ? null : "running");
        }

        try
        {
            await RetainedWorkVerification.VerifyAsync(Rpc, Owner);
            Check(scenario == "pass" && passes == 2 && activeReads == 2 && stalledReads == 0 && ownershipChecks == 1,
                "The retained work check skipped a recheck, touched stalled metadata or accepted an unsafe scenario.");
        }
        catch (InvalidDataException error) when (scenario != "pass")
        {
            var expected = scenario switch
            {
                "changed-terminal" => "A completed native turn changed during the update check.",
                "missing-terminal" => "Stalled metadata unavailable.",
                "unverified-owner" => "Setup could not verify an independent shared Desktop owner for an active turn.",
                "new-active-work" => "Native work changed while Setup verified Desktop ownership.",
                _ => throw new InvalidOperationException("Unexpected retained check case.")
            };
            Check(error.Message == expected, "The retained update did not fail at the intended boundary.");
            Check(stalledReads == (scenario is "missing-terminal" or "new-active-work" ? 1 : 0),
                "The fallback admitted an unverified thread or sent an unnecessary metadata request.");
        }
    }

    private static async Task VerifyQuotaFailureAsync(string scenario, string? expectedError)
    {
        var metadataReads = 0;
        var queueReads = 0;
        var goalReads = 0;
        Task<JsonDocument> Rpc(string method, object parameters)
        {
            var input = JsonSerializer.SerializeToElement(parameters);
            if (method is not ("thread/loaded/list" or "thread/list"))
                Check(input.GetProperty("threadId").GetString() == Stalled, "The quota check used a different thread.");
            object response;
            switch (method)
            {
                case "thread/loaded/list":
                    response = new { data = new[] { Stalled }, nextCursor = (string?)null };
                    break;
                case "thread/list":
                    response = new { data = new[] { new { id = Stalled, status = new { type = "systemError" } } }, nextCursor = (string?)null };
                    break;
                case "thread/read":
                    metadataReads++;
                    Check(!input.GetProperty("includeTurns").GetBoolean(), "The quota check requested unbounded history.");
                    response = new { thread = new { id = Stalled, ephemeral = scenario == "ephemeral", status = new
                    {
                        type = scenario == "changed-status" && metadataReads == 2 ? "idle" : "systemError",
                        activeFlags = scenario == "pending-input" ? new[] { "waitingOnUserInput" } : Array.Empty<string>()
                    } } };
                    break;
                case "thread/turns/list":
                    Check(input.GetProperty("limit").GetInt32() == 1 && input.GetProperty("sortDirection").GetString() == "desc",
                        "The quota check did not request exactly the latest turn.");
                    response = new { data = new[] { new
                    {
                        id = scenario == "changed-turn" && metadataReads == 2 ? ActiveTurn : TerminalTurn,
                        status = "failed", error = new { codexErrorInfo = scenario == "other-error" ? "internalServerError" : "usageLimitExceeded" }
                    } } };
                    break;
                case "thread/queue/list":
                    queueReads++;
                    Check(input.GetProperty("limit").GetInt32() == 1, "The quota check requested an unbounded queue.");
                    response = new { data = scenario == "queued" ? new[] { new object() } : Array.Empty<object>(), nextCursor = (string?)null };
                    break;
                case "thread/goal/get":
                    goalReads++;
                    response = new { goal = scenario == "active-goal" ? new { threadId = Stalled, status = "active" } : null };
                    break;
                default:
                    throw new InvalidOperationException("Unexpected quota-work RPC.");
            }
            return Task.FromResult(JsonDocument.Parse(JsonSerializer.Serialize(response)));
        }

        try
        {
            await RetainedWorkVerification.VerifyAsync(Rpc, (_, _) => throw new InvalidOperationException("A quota failure is not an active turn."));
            Check(expectedError is null && metadataReads == 2 && queueReads == 2 && goalReads == 2,
                "The retained update accepted an unsafe quota failure or skipped a recheck.");
        }
        catch (InvalidDataException error) when (expectedError is not null)
        {
            Check(error.Message == expectedError, "The retained update did not refuse quota work at the intended boundary.");
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
