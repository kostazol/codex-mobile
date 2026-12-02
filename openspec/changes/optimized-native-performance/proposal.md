# Repeatable optimized native performance — R08

The current APK is non-debuggable but unoptimized, and its merged library profile
does not establish app-owned critical-journey coverage. The single functional
cold-start check is retained, not treated as a repeated performance experiment.

Add an isolated com.android.test Macrobenchmark/profile producer, real restored
conversation startup and bidirectional reading journeys, explicit automated
profile collection, R8/resource shrinking and source/artifact-bound evidence.
Generation uses BaselineProfileRule on a non-minified producer; AGP consumes its
actual generated app rules from src/main. The benchmark target inherits the
shipping preview configuration and alone enables shell profiling. Ordinary
builds never regenerate source profiles or launch a device.

Preserve every accepted feature/check, package/signature/data, authentication,
loopback/TLS policies, native gates and 3000 ms functional timing budget. Compare
controlled unoptimized/optimized artifacts and compilation modes. Emulator output
is explicitly diagnostic; representative physical ARM/API/font-scale acceptance
remains a later separately authorized pass. No physical installation, production
data write or Desktop/server/proxy/VPN restart belongs to this change.
