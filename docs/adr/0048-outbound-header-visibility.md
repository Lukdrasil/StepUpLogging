# ADR 0048 - Outbound header visibility

- Status: Accepted
- Date: 2026-12-16

## Context

Since .NET 9, the header Trace events of `IHttpClientFactory` clients (EventId 102 and 103) mask every header value as
`*` unless the client sets `HttpClientFactoryOptions.ShouldRedactHeaderValue`. That one predicate masks both the message
text and the per-header properties. With nothing set, an incident log of a failed call shows no `User-Agent`, no
`Retry-After` and no upstream request ID. Inbound request logging masks with a deny-list instead: the sensitive headers.

## Decision

**D1. Outbound uses an allow-list.** Only a visible outbound header shows its value, and every other value stays masked,
as .NET masks it. The built-in list holds headers that carry no secret or personal data and help an investigation. Two
reviews (Fable and Opus) agreed on this list. A consumer replaces the list or only extends it. Rejected: a deny-list
built from the sensitive headers, which shows the next vendor's unlisted header that carries a credential as soon as it appears.

**D2. Precedence: library default, then the client, then the sensitive list.** The library sets its predicate as a
default for every client. A client's own `RedactLoggedHeaders` replaces it, because .NET runs defaults before per-client
settings, in either registration order. A post-configure step applied last masks every sensitive header, whatever
predicate a client chose. Rejected: the library overriding a client's own choice, and a client being able to show a
sensitive header.

**D3. The sensitive list is the never-log list for both directions.** `WWW-Authenticate` leaves it: it is a response
header, so it never had an effect inbound. A Bearer challenge's `error` field is also the best diagnostic of a 401. Its
value becomes opt-in, because Negotiate and NTLM challenges carry session data. `Set-Cookie`, `Proxy-Authenticate`,
`Authentication-Info` and `X-Amz-Security-Token` join the list. Client IP headers are sensitive outbound unless
`ClientIpLogging` is `Full`, the stricter of the two modes, because the predicate gets no status code.

**D4. The library's own clients keep .NET's default.** The audit drain and the OTLP exporters get no library default, so
every value they log stays masked.

## Consequences

- A behaviour change, shipped in 10.2.0: factory clients log the values of the visible headers. Setting
  `VisibleOutboundHeaders` to `[]` restores mask-all.
- A visible header's value does not pass through `RedactionRegexes` unless `RedactLogEventProperties` is on, because the
  predicate can only mask a whole value.
- These events are `Verbose`, so they are exported only with a `Verbose` `CategoryFloors` entry on
  `System.Net.Http.HttpClient` and a `Verbose` step-up level, or in Diagnostic mode with `DiagnosticLevel` `Verbose`.

## Amendment (10.3.0): the header properties follow the masked text

On .NET 10 a header event carries two copies of the headers: the `HttpHeadersLogValue` text, masked by the client's
predicate, and one property per header with the raw values. A structured output (OTLP, JSON console, file) exported a
masked `Authorization` in the message and the raw value in the property. .NET 11 masks both.

**D5. Each header property takes the value of its line in the masked text.** A gated root enricher,
`HttpClientHeaderPropertyEnricher`, rewrites the header properties of every `System.Net.Http.HttpClient.*` event that
carries the text, so the predicate D1 to D4 decide stays the only rule and no second reader of `HttpClientFactoryOptions`
appears. On .NET 11 it writes the values the properties already hold, as scalars. A header with no line in the text is
left unchanged. Rejected: evaluating each client's predicate again in the enricher, which would duplicate D2 and need the
client name parsed from the category.

