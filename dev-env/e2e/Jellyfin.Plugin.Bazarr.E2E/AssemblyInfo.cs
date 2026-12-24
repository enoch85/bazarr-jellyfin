using Xunit.Sdk;
using Xunit.v3;

// Every test shares one Jellyfin server, one plugin configuration and one FakeBazarr port.
[assembly: Parallelization(Mode = ParallelMode.None)]
