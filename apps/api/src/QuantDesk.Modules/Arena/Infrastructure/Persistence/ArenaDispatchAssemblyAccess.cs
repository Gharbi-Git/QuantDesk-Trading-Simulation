using System.Runtime.CompilerServices;

// The trusted settlement/dispatch assembly shares the local Arena transaction boundary.
[assembly: InternalsVisibleTo("QuantDesk.Exchange.Outcomes.Settlement")]
