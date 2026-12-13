using SW0015.CommunicationChecks;

var checks = new (string Name, Func<Task> Check)[]
{
    ("Value, quiet hours, opt-in and mute", () =>
    {
        CommunicationChecks.ValueAndQuietHours();
        return Task.CompletedTask;
    }),
    ("Submit, dedupe, expiry and owner isolation", () =>
    {
        CommunicationChecks.SubmitDedupeExpiryAndIsolation();
        return Task.CompletedTask;
    }),
    ("Daily limit and minimum interval", () =>
    {
        CommunicationChecks.DailyLimitAndMinimumInterval();
        return Task.CompletedTask;
    }),
    ("Delivery, receipts, retry and focus", CommunicationChecks.DeliveryReceiptsAndFocusAsync),
    ("Validation and no focus theft", () =>
    {
        CommunicationChecks.ValidationAndNoFocusTheft();
        return Task.CompletedTask;
    }),
};

foreach ((string name, Func<Task> check) in checks)
{
    await check().ConfigureAwait(false);
    Console.WriteLine($"PASS {name}");
}

Console.WriteLine($"SW-0015 communication checks passed ({checks.Length} groups).");
