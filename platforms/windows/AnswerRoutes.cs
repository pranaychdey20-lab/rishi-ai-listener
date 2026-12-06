using System;
using System.Collections.Generic;
using System.Linq;

namespace Margin
{
    public sealed class AnswerAccount
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Provider { get; set; }
        public ApiConnection Connection { get; set; }
        public string[] Models { get; set; }

        public AnswerAccount Snapshot()
        {
            return new AnswerAccount { Id = Id, Name = Name, Provider = Provider,
                Connection = Connection == null ? null : Connection.Snapshot(), Models = Models };
        }
    }

    public sealed class AnswerRoute
    {
        public string AccountId { get; set; }
        public string Provider { get; set; }
        public string Model { get; set; }
        public bool Compare { get; set; }
        public string Effort { get; set; }

        public AnswerRoute Snapshot() { return (AnswerRoute)MemberwiseClone(); }

        internal string Key { get { return (AccountId ?? Provider) + "|" + (Model ?? ""); } }
    }

    public sealed class AnswerVariant
    {
        public string ModelLabel { get; set; }
        public string Body { get; set; }
    }

    internal static class AnswerRoutes
    {
        public const int MaxComparisons = 3;
        public static readonly string[] ApiProviders = { "OpenAI API", "Claude API", "Groq API", "OpenAI-compatible API", "Anthropic-compatible API" };

        public static AnswerRoute Primary(Settings settings)
        {
            var selected = settings.PrimaryRoute;
            if (selected != null && ModelTesting.Eligible(settings, selected)) return selected;
            var route = new AnswerRoute { Provider = settings.Provider, Model = settings.Model };
            string accountId;
            if (settings.MigratedApiAccounts.TryGetValue(route.Provider, out accountId)) route.AccountId = accountId;
            if (settings.DisabledCliProviders.Contains(route.Provider)) route.Model = null;
            else if (!ModelTesting.Eligible(settings, route))
                route.Model = ModelTesting.VerifiedModels(settings, route).FirstOrDefault();
            return route;
        }

        public static Settings Resolve(Settings settings, AnswerRoute route)
        {
            var request = settings.ShallowSnapshot();
            request.Provider = route.Provider;
            request.RoutedModel = route.Model ?? "";
            request.RoutedEffort = route.Effort;
            request.RoutedAccount = settings.Accounts.FirstOrDefault(account => account.Id == route.AccountId);
            if (!string.IsNullOrEmpty(route.AccountId) && request.RoutedAccount == null)
                throw new InvalidOperationException("Choose an existing provider account in Settings.");
            return request;
        }

        public static string AccountLabel(Settings settings, AnswerRoute route)
        {
            var account = settings.Accounts.FirstOrDefault(item => item.Id == route.AccountId);
            string name;
            if (account != null) name = account.Name;
            else settings.ApiAccountNames.TryGetValue(route.Provider, out name);
            return string.IsNullOrWhiteSpace(name) ? route.Provider : name + " (" + route.Provider + ")";
        }

        public static string Label(Settings settings, AnswerRoute route)
        {
            return AccountLabel(settings, route) +
                " · " + (string.IsNullOrWhiteSpace(route.Model) ? "No tested model" : route.Model);
        }

        public static AnswerRoute[] Chain(Settings settings, AnswerRoute primary)
        {
            var keys = new HashSet<string> { primary.Key };
            return settings.FallbackRoutes.Where(route => route != null && ModelTesting.Eligible(settings, route) && keys.Add(route.Key)).ToArray();
        }
    }
}
