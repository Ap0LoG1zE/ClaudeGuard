using System.Collections.Generic;

namespace ClaudeGuard
{
    // A routing list, never an allowlist for direct connections. Windows still
    // blocks outbound connections to ANY remote address for each protected EXE.
    internal static class ProtectedDestinations
    {
        static readonly string[] Suffixes = {
            "claude.ai",
            "anthropic.com",
            "claude.com",
            "claudeusercontent.com",
            "claude.app",
            "claudemcpcontent.com",
            "clau.de",
            "intercom.io",
            "intercomcdn.com",
            "intercomassets.com",
            "intercom-messenger.com",
            "us5.datadoghq.com",
            "browser-intake-us5-datadoghq.com",
            "r.stripe.com",
            "us.sentry.io",
            "siftscience.com",
            "fcmtoken.googleapis.com",
            "claudemcpclient.com",
            "servd-anthropic-website.b-cdn.net",
            "anthropic.auth0.com",
            "anthropic-com.ghost.io",
            "anthropic.com.cdn.cloudflare.net",
            "claude.dev",
            "claude.site",
            "claudeacademy.com",
            "claude.new",
            "ant.dev",
            "anthropic.team",
            "antspace.dev",
            "chatbotclaude.com",
            "claudepages.dev",
            "claudestudio.com",
            "hcaptcha.com",
            "challenges.cloudflare.com",
            "withpersona.com",
            "yoti.com",
            "statsigapi.net",
            "usefathom.com",

            // https://help.openai.com/en/articles/9247338
            // auth.openai.com and ws.chatgpt.com are covered by their parents.
            "chatgpt.com",
            "openai.com",
            "oaistatic.com",
            "oaiusercontent.com",
            "oaistatsig.com",
            "ct.sendgrid.net",
        };

        // Shared services are matched by exact host, not by provider domain.
        static readonly string[] Hosts = {
            "cdn.openaimerge.com",
            "cdn.workos.com",
            "forwarder.workos.com",
            "frontend-apps-multi-region.workos.com",
            "humb.apple.com",
            "images.workoscdn.com",
            "js.stripe.com",
            "o207216.ingest.sentry.io",
            "o33249.ingest.sentry.io",
            "rum.browser-intake-datadoghq.com",
            "setup.workos.com",
            "workos.imgix.net",
        };

        static readonly string[] Networks = {
            "34.8.0.0/16",
            "160.79.104.0/21",
            "153.61.208.0/20",
            "153.61.224.0/22",
        };

        internal static string[] Routes(string proxy)
        {
            var rules = new List<string> { "IP-CIDR6,::/0,REJECT,no-resolve" };
            foreach (string domain in Suffixes)
                rules.Add("DOMAIN-SUFFIX," + domain + "," + proxy);
            foreach (string host in Hosts)
                rules.Add("DOMAIN," + host + "," + proxy);
            foreach (string cidr in Networks)
                rules.Add("IP-CIDR," + cidr + "," + proxy + ",no-resolve");
            // New endpoints and unclassified traffic use the same dedicated exit.
            rules.Add("MATCH," + proxy);
            return rules.ToArray();
        }
    }
}
