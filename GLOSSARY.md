# Lukdrasil.StepUpLogging

A logging library for ASP.NET Core that decides what an application's logs export: how verbose they are, and which values in them stay hidden.

## Header values in logs

**Sensitive header**:
A header whose value never appears in any log, whatever any other setting says, inbound or outbound.
_Avoid_: secret header, protected header

**Visible outbound header**:
A header of an outgoing HTTP call whose value is logged as it is, because it is listed as visible and is not a sensitive header.
_Avoid_: allowed header, safe header, logged header

**Masked header value**:
A header value replaced in the log by a fixed marker, so the header's name stays and its value is gone.
_Avoid_: hidden value, starred value; "redacted" is kept for values rewritten by the redaction patterns
