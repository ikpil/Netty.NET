# OpenSSL port

[File inventory](openssl-parity.tsv) · [Native binding map](openssl-bindings.tsv) · [Netty](https://github.com/netty/netty/tree/6416031822ea659beb0a684b16f15680b9282c78) · [netty-tcnative](https://github.com/netty/netty-tcnative/tree/d792098c968da2bdd85cb645a25c2c02e4ff8384)

Netty 4.2.21.Final and its BOM select netty-tcnative 2.0.85.Final.
The boringssl-snapshot profile overrides that version. The binding version and the
runtime OpenSSL version are independent.

## Reproduce

Keep sibling clones named netty and netty-tcnative with the tags below.
Run from the Netty.NET root.

```sh
git -C ../netty rev-parse netty-4.2.21.Final^{commit}
git -C ../netty-tcnative rev-parse netty-tcnative-parent-2.0.85.Final^{commit}
python -m pip install --target artifacts/netty-parity-audit/parser-deps tree-sitter==0.27.0 tree-sitter-java==0.23.5 tree-sitter-c-sharp==0.23.5
python tools/openssl-parity/audit.py
```

The script checks both commits and both Maven properties. It inventories every
tracked tcnative file, all Netty Java files under ssl, SocketSsl sources and all
Java and Maven files mentioning OpenSSL, BoringSSL, tcnative or ResumableX509.
QUIC, examples, build files and other providers provide context.

The local artifacts/netty-parity-audit/openssl-members.tsv lists declarations,
source lines and direct TCN_IMPLEMENT_CALL locations. Counts include nested
types and constructors. Tests count annotated declarations once, before
inheritance and parameter expansion. Native counts include separate QUIC JNI.
C# candidates use the SSL file stem, declaring type, method name and arity.
The mapped interfaces in source_type, including IOpenSslPrivateKeyMethod,
omit the C# prefix during comparison.
A dash means no mechanical match. Renames, overloads, properties, fields,
inherited tests, JNI registration and behavior need manual review.
The checkpoints and the [test review](openssl-test-review.tsv) record manual
comparisons. Regenerating the inventory leaves the review intact.

## OpenSSL test review

The [104-row review](openssl-test-review.tsv) uses Netty 4.2.21.Final and
Netty.NET at `98bed52a8f5fb7977aa0b618e0d41002605eeb31`. From
`openssl-members.tsv`, select test declarations under `/handler/ssl/` whose
Java filename contains `OpenSsl`. Of 167 declarations, 63 had a same-name
public C# method in the matching file under `test/Netty.NET.Handler.Tests/Ssl`
(case insensitive, void, Task or ValueTask). Those 63 are outside this review.
At that revision, 81 of the other 104 had a name match in a different file. Check the actual
client and server providers, inputs, callbacks, resource lifetime and assertions
before marking a row complete. Each row counts once before parameter expansion.

| Java test group | 포팅 완료 | 테스트 누락 | 구현 수정 필요 | .NET 환경 차이로 인한 불가피한 제외 | Total |
| --- | ---: | ---: | ---: | ---: | ---: |
| OpenSslEngineTest | 11 | 23 | 0 | 1 | 35 |
| JDK client, OpenSSL server | 0 | 16 | 0 | 5 | 21 |
| OpenSSL client, JDK server | 2 | 9 | 0 | 5 | 16 |
| Conscrypt interop, both directions | 0 | 0 | 0 | 29 | 29 |
| OpenSslCertificateExceptionTest | 0 | 2 | 0 | 0 | 2 |
| OpenSslRenegotiateTest | 0 | 1 | 0 | 0 | 1 |
| Total | 13 | 51 | 0 | 40 | 104 |

Filter by `disposition` to plan work. The **40** rows marked 테스트 대조
need equivalent tests, including cases with partial coverage. The **13**
verified declarations cover the original 11 implementation gaps below and
two negative controls. The OpenSSL client rejects the mismatched IP with
either an OpenSSL or an SslStream server when no matching SNI is supplied.

| Implementation area | Rows | Source evidence |
| --- | ---: | --- |
| NPN | 1 | The client selects from the server list over TLS 1.2. Combined mode prefers ALPN. See setNpnProtos0 in the [binding map](openssl-bindings.tsv). |
| Temporary DH configuration | 4 | All four wrap tests set TMP_DH_KEYLENGTH. Netty calls SSLContext.setTmpDHLength. Preserve protocol and cipher availability checks. |
| Server SNI matching | 3 | SSLContext.SetSniHostnameMatcher registers the callback. The engine checks encoded names with CheckSniHostnameMatch. |
| TLS 1.2 session API | 1 | SSL.getMasterKey uses the borrowed session. The record test requires the original CBC suite. |
| HTTPS with explicit SNI | 2 | OpenSslX509TrustManager checks the requested DNS name when the peer is an IP address. Both provider pairs use the same SSLEngineTest assertions. |

Keep the 18 upstream disabled declarations on hold (11 missing tests and
7 Conscrypt cases). Four more Conscrypt declarations skip their assertions.
The 40 exclusions apply to exact contracts in the current .NET backends.
They comprise 29 JVM Conscrypt cases, 10 mixed-provider cases requiring
JSSE handshake sessions, signature lists or session cache controls unavailable
through SslStream, and one Java AlgorithmConstraints setter case.
Revisit these decisions if provider capabilities change.

Line numbers and same-name candidates refer to the baseline revision.
Java locations refer to `handler/src/test/java/io/netty/handler/ssl`.
C# locations refer to the SSL test directory above and
`src/Netty.NET.Handler/Ssl`, including Tcnative subdirectories.
`upstream_conditions` highlights relevant guards. A dash leaves the class
and parameter source defaults in effect. JDK denotes the SslStream side
of a C# comparison. Update each row against its Java declaration when
porting it and retain the original conditions.

## Native test dependencies

Use matching OpenSSL 3 libraries and their runtime dependencies. The Git for
Windows x64 build tested here loads zlib1.dll during SSL_CTX_new. Copying only
libcrypto-3-x64.dll and libssl-3-x64.dll left a DSO error on the calling thread,
which parseX509Chain reported on the first handshake. Include the matching
zlib1.dll beside the test executable for this build. Run the handshake fixture
in a fresh process to check initialization independently of test order.

### Optional Linux BoringSSL backend

Build from the repository root with Bash, curl, CMake, Ninja, Go, Perl and
G++ on Linux. The script verifies the archive digest before building the
non-FIPS revision selected by netty-tcnative. Set BORINGSSL_ARCHIVE to
use a local copy of the same GitHub tarball. See the upstream
[license](https://github.com/google/boringssl/blob/0226f30467f540a3f62ef48d453f93927da199b6/LICENSE)
before redistributing binaries.

```sh
bash native/boringssl/build.sh artifacts/boringssl
dotnet build test/Netty.NET.Handler.Tests
env LD_LIBRARY_PATH="$PWD/artifacts/boringssl" io.netty.handler.ssl.openssl.backend=boringssl \
  dotnet test/Netty.NET.Handler.Tests/bin/Debug/net11.0/Netty.NET.Handler.Tests.dll \
  -namespace Netty.NET.Handler.Tests.Ssl -reporter verbose
```

Select the backend before the first native call. The default is OpenSSL 3.
The BoringSSL loader requires libnetty_boringssl.so ABI 1 beside the assembly
or on the library search path. If missing, OpenSsl reports unavailability.
Explicitly select SslProvider.OPENSSL to require the native provider.

### Windows x64 BoringSSL

Use CMake 3.24 or newer, Visual Studio 2022 C++ build tools and NASM on PATH.
CMake verifies the same archive as the Linux script. For offline builds pass
`-DBORINGSSL_ARCHIVE=path/to/source.tar.gz` when configuring. Install the
bridge beside the application assembly. The opt-in setting is process-wide.

```powershell
cmake -S native/boringssl -B artifacts/native -G "Visual Studio 17 2022" -A x64
cmake --build artifacts/native --config Release --target netty_boringssl
dotnet build test/Netty.NET.Handler.Tests
$dir = "test/Netty.NET.Handler.Tests/bin/Debug/net11.0"
cmake --install artifacts/native --config Release --component bridge --prefix $dir
${env:io.netty.handler.ssl.openssl.backend} = "boringssl"
dotnet "$dir/Netty.NET.Handler.Tests.dll" -namespace Netty.NET.Handler.Tests.Ssl -reporter verbose
```

### macOS BoringSSL

Build separately on Intel and Apple Silicon with Xcode command line tools
and CMake 3.24 or newer. As in netty-tcnative, the deployment target is 11.
Install the dylib beside the assembly before starting the process.

```sh
cmake -S native/boringssl -B artifacts/native -DCMAKE_BUILD_TYPE=Release
cmake --build artifacts/native --target netty_boringssl --parallel 4
dotnet build test/Netty.NET.Handler.Tests
dir=test/Netty.NET.Handler.Tests/bin/Debug/net11.0
cmake --install artifacts/native --component bridge --prefix "$dir"
env io.netty.handler.ssl.openssl.backend=boringssl \
  dotnet "$dir/Netty.NET.Handler.Tests.dll" -namespace Netty.NET.Handler.Tests.Ssl -reporter verbose
```

## Checkpoints

1. Reviewed OpenSslSessionId, OpenSslSessionTicketKey and tcnative SessionTicketKey.
   OpenSslSessionContractTest is a .NET differential test. The Java probe used the
   pinned classes with EmptyArrays.EMPTY_BYTES supplied as an empty byte array.
   It checked signed byte hashes, string output, copies, sizes and length errors.
   End-to-end ticket resumption still depends on the native context.
2. Reviewed SSL.version, versionString, clearError, getLastErrorNumber,
   getLastError and getErrorString against openssl-dynamic/src/main/c/ssl.c.
   LibCrypto resolves OpenSSL 3 exports directly in place of the JNI bridge.
   OpenSslNativeContractTest checks version consistency and empty queue behavior
   on Windows x64 and Linux x64. It requires a discoverable libcrypto 3.
   A loaded crypto library alone does not establish TLS provider availability.
   Non-empty queue behavior still needs a real failing native operation.
3. Reviewed SSL.newMemBIO, bioWrite and freeBIO in ssl.c against the dynamic
   OpenSSL branch. OpenSslNativeContractTest reproduces the byte count check
   in KeyLogCallbackTest.toBio and reads back the bytes via BIO_read. A span
   bounds check protects the managed buffer passed to the native call.
4. Reviewed the three ReferenceCountedOpenSslContext.toBIO overloads, newBIO
   and freeBio against b963595988d729e83cedddb180a5e24085b9e494 and the pinned
   tag. A scoped span carries the reader offset into the synchronous write.
   Free the BIO on managed marshalling exceptions as well as short writes.
   OpenSslPemBioContractTest checks ownership, heap copy cleanup, direct slices
   and allocation failure. The context remains internal and incomplete.
   PemEncodedTest.testPemEncodedOpenSsl and testPemEncodedOpenSslRef still
   require a working provider and a server context.
5. Reviewed SSLContext.make, free, getSslCtx, getOptions, getMode and the
   three session cache getters against sslcontext.c (OpenSSL 3 branch).
   OpenSslContextContractTest checks the actual native methods, protocol masks,
   option flags, cache defaults and attached context state. SafeHandle owns
   SSL_CTX and the managed state in place of JNI pointers and an APR pool.
   Constants and control codes follow OpenSSL 3 include/openssl/ssl.h.in.
   These checks do not establish provider availability or a working handshake.
6. Reviewed SSL.newSSL, freeSSL, isInInit, doHandshake, getError and
   getHandshakeCount against ssl.c. Connection retains the context until
   SSL_free, including its managed state. OpenSslConnectionContractTest
   exercises both roles, the verification snapshot and handshake-start callback.
   It now uses the custom BIO to reach the retry branch checked by
   KeyLogCallbackTest.
7. Reviewed bioSetByteBuffer, bioClearByteBuffer, bioFlushByteBuffer and both
   length queries against ssl.c. ByteBufferBio uses Memory<byte> slices to
   retain the active range without storing a movable managed address. Its
   contract tests cover wrap-around, retry, partial writes and drain order.
   Reviewed bioNewByteBuffer and the dynamic bioSetFd no-op. The shared
   BIO_METHOD roots all seven callbacks. SSL_set_bio transfers both sides to
   the same SSL connection. OpenSslNativeBioTest checks retry flags, control
   commands, strings, replacement and release through native OpenSSL calls.
8. OpenSslByteBufferHandshakeTest uses KeyLogCallbackTest's ten-step loop,
   input consumption, append, flush and version assertions for TLS 1.2 and
   1.3. Reviewed SSLContext.setOptions, SSL.getVersion and getVersionInt.
   The temporary RSA CA now passes through the ported parseX509Chain,
   parsePrivateKey and setKeyMaterial sequence. The caller releases both
   handles and BIOs before starting the handshake. The client now registers
   the test-only verifier from KeyLogCallbackTest.newClientContext. The key
   logging tests remain open.
9. Reviewed SSL.writeToSSL, readFromSSL and sslPending against ssl.c and
   ReferenceCountedOpenSslEngine. The handshake fixture also exchanges
   application data in both directions and checks offsets and pending bytes
   after a partial read. Span bounds protect the synchronous native call.
10. Reviewed SSL.parseX509Chain and freeX509Chain against ssl.c. The native
    X509 stack owns each successfully pushed certificate. Check order, normal
    PEM exhaustion, malformed input after a valid certificate and error cleanup.
    Reviewed parsePrivateKey and freePrivateKey against ssl.c and
    tcn_load_pem_key_bio in sslutils.c. Reuse the Java modified UTF-8 encoder
    without the DataOutput length prefix. Test encrypted and unencrypted keys,
    incorrect passwords, BIO reset and native error queue cleanup.
11. Reviewed SSL.setKeyMaterial against ssl.c and the call in
    ReferenceCountedOpenSslEngine. OpenSSL retains the leaf, optional key and
    additional certificates. Clear the previous chain before adding entries
    after the leaf. Tests cover repeated installation, removal, mismatched keys
    and native ownership after caller release. The deprecated setKeyMaterialClientSide
    returns owned leaf and key references separately and appends only the
    remaining certificates. OpenSslKeyMaterialManager in 4.2.21 calls the
    regular setKeyMaterial path for both sides.
    Reviewed SSLContext.setVerify and SSL.setVerify against tcn_set_verify_config.
    The connection copies the initial mode and depth. Ignored mode and negative
    depth preserve their previous values independently.
    Ported CertificateVerifier and CertificateVerifierTest from tcnative.
    All 66 constants follow native_constants.c and OpenSSL 3 x509_vfy.h.
    The .NET reflection test enumerates public static fields directly.
12. Reviewed SSLContext.setCertVerifyCallback and SSL_cert_verify for the
    dynamic OpenSSL 3 branch. Bound the DER chain to the connection depth,
    preserve the native authentication method and record the X509 result on
    every return. A managed exception is rethrown after native control returns.
    OpenSslVerifyContractTest checks mutual TLS 1.2 and 1.3, certificate order,
    rejection, depth truncation, replacement, removal and exception propagation.
    Reviewed setCertificateCallback, setUseTasks and getTask against sslcontext.c
    and ssl.c. ICertificateCallback receives the live connection in place of
    a JNI pointer. The context map holds weak references to avoid keeping
    a SafeHandle alive through its own GCHandle. Tests cover inline
    and delegated success, failure, callback replacement and one-shot tasks.
    OpenSslKeyMaterialProvider retains a single cache entry by key and
    certificate identity. IX509KeyManager adapts the Java alias, key and chain
    contract to X509Certificate2, AsymmetricAlgorithm and OpenSslPrivateKey.
    OpenSslKeyMaterialProviderTest uses the original PKCS12 and PEM fixtures
    and checks the caller and cache references independently.
    OpenSslKeyMaterialManager and the two context callbacks use SSL.Connection
    as the native callback handle. The session context owns the provider
    and destroys its cache on release. TLS 1.3 tries peer signature algorithms in
    order before falling back to authenticationMethods. Filtering duplicate
    key types also removes duplicate converted signature names in that pass.
    OpenSslKeyMaterialManagerTest preserves testChooseClientAliasReturnsNull.
    Native integration cases check the issuer DER, peer certificates, ordered
    EC then RSA selection and handshake failures with and without tasks.
    The deprecated setCertRequestedCallback remains separate from KeyManager
    registration. Its client callback supplies leaf and key output pointers
    through setKeyMaterialClientSide. Both TLS versions verify the requested
    issuer and the certificate actually delivered to the peer.
    OpenSslEngineMap registers each SSL.Connection after initialization and
    removes it before SSL_free. The context retains only weak references.
    OpenSslEngineMapTest ports leakedEngineIsReclaimedWhileContextAlive.
    The raw SafeHandle tests check deferred release. The reference-counted
    fixture also asserts the original parent count transition from 2 to 1.
    SSLContext.setCACertificateBio follows sslutils.c SSL_CTX_setup_certs for
    OpenSSL. Each certificate is freed after its subject has been copied.
    The mutual handshake tests verify the issuer received over the wire.
    AbstractCertificateVerifier resolves the engine before decoding the chain.
    The server checks client trust and publishes the accepted issuers. The
    client checks server trust. Extended callbacks receive SSL.Connection.
    OpenSslX509TrustManager adapts X509ChainPolicy and the validation delegate.
    It advertises explicit custom roots only. System trust uses the platform
    chain builder without enumerating the system store for CertificateRequest.
    Engines apply the endpoint identification setting per connection and
    validate the peer host on the individual session. The raw BIO fixture
    can supply a fallback host. Tests use a shared context for a valid
    hostname and a mismatch and check that the alert precedes failure.
    SunJSSE private field access in OpenSslX509TrustManagerWrapper is JVM-only.
    OpenSslErrorTest ports the native TLS 1.2 cases of SslErrorTest.testCorrectAlert
    in both directions. CertPathValidatorException carries the three reasons
    missing from the CLR exception hierarchy. A trust failure records the
    pending cause and returns an X509 error so the peer can receive the alert.
    The engine propagates the cause after flushing the alert.
    Mutual TLS 1.2 and 1.3 tests exercise managed trust and key selection.
13. OpenSsl availability, contexts, session cache and engine.
    OpenSsl.isAvailable reports native binding initialization independently of
    the public SslProvider engine. The OpenSSL 3 dynamic binding calls
    OPENSSL_init_ssl directly. See step 20 for optional ENGINE selection.
    noOpenSsl and the first initialization cause are cached per process.
    A temporary server context probes supported groups and cipher lists.
    OpenSslTest covers the four upstream checks for the OpenSSL branch,
    plus version and cause behavior. See step 24 for BoringSSL.
    ReferenceCountedOpenSslContext now owns the native context, filters
    duplicate suites in input order, applies the OpenSSL defaults and frees
    the context on initialization failure or final release. NewEngine0
    retains the parent before SSL_new and releases it on engine deallocation.
    OpenSslContextLifecycleTest uses a test subclass of the abstract context
    to verify both negotiated cipher names and versions, parent ownership,
    failure cleanup and rejection of use after release. The constructor covers
    default context options and the cipher filter. Additional options
    are still pending.
    ReferenceCountedOpenSslClientContext now sets up optional client key material,
    SSL_VERIFY_PEER, trust callbacks and session settings. OpenSslClientContextTest
    drives a native BIO handshake and checks ownership and paired inputs. The
    single-chain .NET adapter covers RSA and EC. External signing remains open.
    Cache flags disable OpenSSL's internal lookup and store as in Netty.
    ReferenceCountedOpenSslServerContext installs key and trust callbacks and
    scopes the session ID before enabling cache mode. NewEngine0 applies client
    auth per SSL connection. OpenSslServerContextTest
    checks NONE, OPTIONAL, REQUIRE and rejection of a missing client certificate.
    SessionIdContextBuilder uses the Netty server seed and big-endian fields.
    ConditionalWeakTable associates 32 random bytes with each manager instance.
    All 14 SslContextSessionIdContextTest cases are ported. Additional
    OpenSslCredential entries and SNI matchers remain pending.
    OpenSslSessionCache stores native references in insertion order. New and
    get callbacks transfer ownership as in tcnative with copy=0 after up_ref.
    OpenSSL 3 follows the non-BoringSSL branch of shouldBeSingleUse.
    OpenSslSessionCacheTest uses TLS 1.2 BIOs for eviction, timeout boundaries,
    invalidation and native lifetime.
    OpenSslClientSessionCache indexes multiple sessions by case-insensitive
    host and port. SSL.Connection runs the engine cache lookup once before
    SSL_do_handshake. OpenSslClientSessionCacheTest adapts the session ID
    check from SocketSslSessionReuseTest to TLS 1.2 BIOs and checks both
    native reuse flags, shared values and fallback after server eviction.
    This does not cover the bootstrap/socket path, a resuming trust manager,
    TLS 1.3 post-handshake tickets or the full engine session API.
    ReferenceCountedOpenSslEngine owns the parent reference independently
    from SSL.Connection. NewConnection remains the low-level BIO test path.
    Engine creation sets up the BIO, client auth, peer-host SNI, TLS 1.3
    ticket option and wrap sizing. The two declared upstream engine tests
    run against internal contexts with TLS 1.2 and 1.3 suites. Inherited
    engine tests are partially covered.
    The engine drives explicit and implicit handshakes, delegated certificate
    selection, single-buffer wrap/unwrap, alert draining and close_notify.
    Native BIO tests exercise TLS 1.2 and 1.3 with tasks on and off. The
    verification alert test uses OpenSSL 3 hostname rejection. The upstream
    asynchronous private-key test is specific to BoringSSL and AWS-LC.
    Contexts share a default enabled protocol array until an engine sets its
    own. Protocol and cipher setters configure the individual native SSL.
    The inherited OpenSslEngineTest checks isolation across three engines
    and re-enabling TLS 1.2 after clearing the protocol list.
    Multi-buffer wrap and unwrap use sliced Memory ranges and report counts
    in EngineResult. Only split headers need a five-byte scratch buffer.
    Tests cover both compatibility modes, a fragmented header, scatter output,
    and 100 consecutive wrap attempts with a one-byte output buffer.
    ExtendedOpenSslSession exposes the same session during and after the
    handshake, with cloned IDs, shared binding values, listener events,
    creation/access times, buffer sizing and negotiated group. Group lookup
    uses the optional OpenSSL 3.2 SSL_get0_group_name export. Packet size
    uses the standard OpenSSL 3 header bound including compression overhead.
    Session certificate APIs preserve the client/server leaf ordering and
    report absent peers via SslPeerUnverifiedException. Keep public DER and
    return caller-owned X509Certificate handles so disposal cannot corrupt
    other callers. TestSessionAfterHandshake covers both key selection paths,
    optional client identity and mutual TLS on TLS 1.2 and 1.3.
    Extended sessions retain the encoded host_name even for invalid DNS
    names. Signature algorithms are converted, deduplicated in order and
    returned as clones. The inherited tests cover all eight upstream SNI
    inputs and query both signature lists during mutual key selection.
    OCSP stapling is opt-in. Only a live client session with a stapled
    response returns a singleton list. The native callback passes the bytes
    through without validating their contents. BIO tests cover TLS 1.2 and
    1.3 with and without a staple, role checks, copies and shutdown.
    ALPN uses tcnative's ASCII wire format and server preference order.
    In 2.0.85.Final sslcontext.c takes selectorFailureBehavior but never
    assigns alpn_selector_failure_behavior on the zeroed context. Preserve
    NO_ADVERTISE on disjoint offers for both selector settings. Recheck
    this when upgrading tcnative. BIO tests verify both peers' selections.
    ReferenceCountedOpenSslContext accepts ALPN or disabled negotiation.
    The engine reads the result after session.handshakeFinished and keeps
    null when no extension or no match is present. TestAlpn and
    TestAlpnCompatibleProtocolsDifferentClientOrder exchange both upstream
    messages over BIOs and check the selected protocol on both engines.
    SslProvider.IsAlpnSupported reports native capability. NPN remains open.
14. SslHandler integration and inherited socket tests. Check renegotiation, delegated tasks and session values separately.
    ReferenceCountedOpenSslContext creates a non-JDK-compatible engine for
    SslHandler. Decode all readable input, execute immediate delegated tasks
    and release the engine on removal or failed SNI/optional replacement.
    EmbeddedChannel tests negotiate ALPN and exchange messages both ways
    over TLS 1.2 and 1.3 with tasks on and off. Verify both parent counts.
    SslContextBuilder now selects OPENSSL when OpenSsl.isAvailable() and
    falls back to JDK (SslStream) otherwise. Explicit OPENSSL_REFCNT
    requires the caller to release the context. OPENSSL supplies finalizers
    for both context and engine. The C# finalizing client and server reuse
    their reference-counted implementations. Java uses a shared OpenSslContext
    base and separate client and server factories.
    The binding supports USE_TASKS, ALPN, OCSP stapling, client auth,
    session settings, SNI and endpoint verification. Use the peer name
    first and configured SNI if the caller supplies no peer host. The BCL
    certificate selectors return certificates instead of aliases, so scope
    each selected private key handle to its native callback. OpenSSL needs
    exportable RSA or ECDSA keys. Only the PKI test bundle loader requests
    exportable keys. The SslStream provider remains explicitly selectable.
    SniHandlerTest includes both native providers, a socket ALPN exchange,
    and local channel replacement with parent reference counts 1, 2, 0.
    SslContextBuilderTest covers the file, combined PEM, manager, key store,
    client auth and invalid cipher cases. Other OpenSSL options, NPN,
    external signing and remaining inherited socket cases stay open.
    OCSP fixtures send the issuer as in getCertificatePathWithRoot except
    on Windows SChannel.
    SniHandlerTest keeps the upstream fragment sizes and assertions for
    all three providers. In the server SslStream adapter, .NET 10 can
    misread a continuation as a new ClientHello, and SChannel rejects
    split headers. Join initial plaintext handshake fragments of the same
    record version up to the 16 KiB TLS plaintext limit. This does not
    change SNI lookup, native OpenSSL input or encrypted records.
15. OpenSslCachingKeyMaterialProvider follows the alias cache and stale-entry
    eviction in Netty 4.2.21.Final. Reads retain without locking. Mutations
    serialize retain and release because ConcurrentDictionary value factories
    may execute more than once. TestMaterialCached and
    TestStaleEntriesEvictedWhenCacheFull run alongside both inherited tests.
    See steps 16 and 17 for the factory tests and context integration.
    Ordinary key managers continue to use OpenSslKeyMaterialProvider
    as in providerFor.
16. OpenSslCachingX509KeyManagerFactory uses the existing .NET equivalents
    of an initialized factory and a dynamic key manager. A fixed
    SslStreamCertificateContext has a stable identity. Selection callbacks
    can return a different certificate for the same local alias and use
    the uncached provider. TestCacheForSunX509 and TestNotCacheForX509
    preserve the provider type checks using those two inputs. They do not
    run Java security providers. The caching provider releases its own
    private-key handle without disposing the supplied certificate.
17. SslContextBuilder.ForServer and KeyManager accept the caching factory.
    The OpenSSL and reference-counted OpenSSL contexts use ProviderFor
    to select key material. Each fixed identity cache belongs to one
    session context and is destroyed with it. Dynamic callbacks select
    the identity per handshake. The SslStream path uses the underlying
    identity or callback directly. Passing the wrapper separately through
    SslContext changes the mechanical name/arity match count.
    TestCachingKeyManagerFactory is a .NET integration test. It checks
    both peers across repeated mutual TLS handshakes, callback selection,
    builder replacement and release of both caches.
18. OpenSslX509KeyManagerFactory and OpenSslPopulatedKeyMaterialProvider
    prepare each distinct non-null alias at provider creation. Store any
    per-alias failure for selection and release both the map references
    and the base provider cache on destruction. ProviderFor checks this
    factory before the lazy cache. CertChainToKeyManagerFactory uses the
    single alias of a supplied chain and key. Custom managers and dynamic
    callbacks retain their existing selection behavior.
    The public Init accepts a fixed SslStreamCertificateContext in place
    of an initialized Java KeyStore. The internal manager path snapshots
    the alias list and borrows the key. OpenSslX509KeyManagerFactoryProviderTest
    inherits six cases including the PKCS#12 fixture and reference counts.
    The .NET builder test exercises initialization, both OpenSSL providers,
    mutual TLS and cleanup. See steps 19 through 21 for multi-alias
    stores, NewEngineBased and NewKeyless.
19. Multi-alias Init snapshots a dictionary of aliases and initialized
    certificate contexts. The .NET store selects by key type and issuer.
    Each provider opens and owns its key handles. Callers retain ownership
    of the supplied certificates. This path requires a native provider.
    The integration test clears the source dictionary and checks both
    identities, issuer selection, unknown aliases and native keys.
20. NewEngineBased accepts a file or certificate array. Load the private
    key for SslContext's "key" alias through ENGINE_load_private_key.
    io.netty.handler.ssl.openssl.engine selects auto registration, an
    engine id or a dynamic module path. Named engines keep an initialized
    reference and use a non-interactive OpenSSL UI backed by the existing
    PEM password callback. Builds without ENGINE exports retain ordinary
    OpenSSL functionality. Dispose the factory to release its native key
    reference. Linux tests used a process-local OpenSSL 3 test engine,
    not a hardware token.
21. NewKeyless supports FileInfo, Stream and certificate arrays. Keep the
    "key" alias and an OpenSslPrivateKey with a null native handle, the
    equivalent of address zero. TestKeylessFactory checks all three inputs,
    array copying, stream ownership, missing aliases and material release.
    External signing is separate. Upstream OpenSslPrivateKeyMethodTest
    requires BoringSSL or AWS-LC. The OpenSSL 3 tests cover keyless
    material creation, not a successful external signing handshake.
22. IOpenSslPrivateKeyMethod exposes sign and decrypt with the 13 TLS
    scheme identifiers from tcnative ssl_private.h. The mapped connection
    supplies the engine and session certificate copies. The adapter stores
    a rejected null result or callback exception on that connection.
    Direct adapter tests cover RSA signature verification with both
    upstream padding choices. This is not a keyless socket handshake.
23. PRIVATE_KEY_METHOD follows SSLContext.setPrivateKeyMethod0 in tcnative
    2.0.85.Final. The callback table uses the sign, decrypt and complete
    ABI from the [BoringSSL](https://github.com/google/boringssl/blob/main/include/openssl/ssl.h)
    and [AWS-LC](https://github.com/aws/aws-lc/blob/main/include/openssl/ssl.h)
    headers. A delegated request uses SSLTask and returns retry until
    completion. Check the output capacity before copying either result.
    Stock OpenSSL 3 libssl
    lacks SSL_CTX_set_private_key_method, so option support is false and
    configuration throws. Direct callback-table tests exercise the managed
    delegates on real SSL pointers, including failure and delegation.
    Step 24 exercises registration and synchronous handshakes on BoringSSL.
    See step 30 for asynchronous callbacks and executor permutations.
24. Linux BoringSSL uses the non-FIPS boringssl-static revision
    0226f30467f540a3f62ef48d453f93927da199b6. One locally bound module
    keeps native objects separate from the system OpenSSL used by SslStream.
    The C++ adapter supplies the control macros used by the .NET binding.
    Retain X509 support for the existing .NET verification callbacks.
    Follow OpenSsl.java for the preferred group and fixed TLS 1.3 suites,
    and ssl.c for peer signature schemes. Exercise all three synchronous
    private key method handshakes. BoringSSL defers TCP session tickets
    until a write (ssl/tls13_server.cc), so consume every record before
    checking the payload, close notification or verification alert.
    See subsequent checkpoints for platform builds. AWS-LC remains separate.
25. SSLSession.ShouldBeSingleUse follows sslsession.c. On BoringSSL,
    ask SSL_SESSION_should_be_single_use for the negotiated session.
    OpenSSL 3 retains the native fallback of false. Check live TLS 1.2 and
    1.3 sessions with both inline and delegated handshakes. The existing
    client invalidation and server cache removal paths consume the result.
26. Windows x64 follows boringssl-static/pom.xml and builds a single DLL
    with MSBuild. Export the adapter alongside the complete static archives.
    BoringSSL SSL_SESSION_get_time returns uint64_t even on Windows.
    Check a value above UINT32_MAX on a standalone native session.
    OpenSslPrivateKeyMethodTest keeps the original JDK client and OpenSSL
    server. Schannel cannot set CipherSuitesPolicy, so constrain the server
    to the original TLS 1.2 suite and check the negotiated client suite.
27. macOS uses the osx-x86_64 and osx-aarch_64 classifiers from
    boringssl-static/pom.xml. Force-load both archives into the dylib
    to retain entry points looked up by NativeLibrary.GetExport.
    The BoringSSL workflow follows the two macOS runners in the pinned
    Netty ci-pr.yml and runs the SSL namespace on .NET 10 and 11.
28. macOS validation exposed two CLR differences. Netty checks JSSE TLS 1.3
    because it delegates to the JDK key and trust managers (netty/netty#11604).
    Our BoringSSL managers use certificate and signature APIs independently
    of SslStream. Probe the native context even if SslStream lacks TLS 1.3.
    Preserve the original BoringSSL cipher aliases. Load mutual_auth_server.p12
    with the macOS temporary keychain and dispose the certificate after use.
29. Restore PkiTestingTlsTest.tlsv13Providers. OpenSsl.supportsKeyManagerFactory
    probes callback registration and installs the original probing certificate
    and private key on the temporary SSL connection. Run RSA 2048 and EC P-256
    against each supported provider, including OPENSSL when JDK lacks TLS 1.3.
30. OpenSslAsyncPrivateKeyMethod and ASYNC_PRIVATE_KEY_METHOD follow
    Netty PR 11460. A Task<byte[]> carries the Java Future and the
    tcnative ResultCallback. Reject simultaneous sync and async options.
    Copy native input before returning retry. Consume the result only
    from complete and check the output capacity there. With USE_TASKS
    disabled invoke directly, handing off only an unfinished operation.
    The engine resets NEED_TASK after completion under its lock and
    SslHandler resumes on the channel executor. A shared LocalChannel
    loop can receive an inline SslStream response inside the task flush.
    Preserve the pending flush for channelReadComplete in that case.
    Run all eight original success combinations, both delegated and inline
    error cases, delayed failures and a shared-loop regression.
31. CompletePendingDecrypt is a .NET native callback contract test based on
    SSLPrivateKeyMethodDecryptTask and tcn_private_key_complete_java.
    The ECDHE handshakes exercise signing. This separate check drives the
    decrypt callback with pending, successful, cancelled and short-output
    cases. Verify a single invocation and an independent input copy.
32. OpenSslContextOption.GROUPS overrides OpenSsl.NamedGroups on both
    client and server contexts. Normalize with GroupsConverter, keep
    first occurrences in preference order and skip the native call for
    an empty list. As in the pinned OpenSsl.isOptionSupported, GROUPS
    is accepted by the builder but absent from the option query.
33. ReferenceCountedOpenSslEngine clones context groups. The CLR has no
    JSSE SSLParameters named-group API, so GetNamedGroups and SetNamedGroups
    implement that portion directly. Reject empty names and duplicate aliases
    before SSL.setCurvesList. Use SSL_set1_groups_list on BoringSSL and
    SSL_ctrl on OpenSSL 3. ConnectWithX25519MLKEM768 checks both paths
    on real TLS 1.3 connections. Preserve the upstream session membership
    assertion wherever the backend exposes the negotiated group (OpenSSL
    before 3.2 lacks SSL_get0_group_name). Also check the exact single group.
34. PkiTestingTlsTest.X25519MLKEM768Interoperability follows the two
    provider directions and three protocol lists from interoperabilityParams.
    Only one peer adds X25519MLKEM768 to its group list. In addition to the
    upstream handshake and session assertion, require the negotiated group
    to belong to the shared classical list. GroupsConverterTest and OpenSslTest
    already cover the pinned aliases and default preference.
35. OpenSslContextOption.MAX_CERTIFICATE_LIST_BYTES follows Netty PRs 13355
    and 17674. Apply the 16 KiB floor to positive limits on both context
    types and preserve zero and negative values. The option query advertises
    support on BoringSSL. Explicit settings reach SSLContext.SetMaxCertList
    on both backends. BoringSSL exports SSL_CTX_set_max_cert_list with a
    size_t argument. OpenSSL 3 implements it through SSL_CTX_ctrl command 51.
    ReferenceCountedOpenSslContextTest checks all five upstream boundaries.
36. OpenSslEngineTest runs the five certificate list scenarios from Netty
    PRs 14811 and 17674 on TLS 1.2 and 1.3 for OPENSSL and OPENSSL_REFCNT.
    Use the X509Bundle key and chain directly in place of temporary PEM files.
    The CLR engine reports handshake failures as AuthenticationException.
    Require EXCESSIVE_MESSAGE_SIZE on both rejection paths. As in the Java
    resumption test, reuse both contexts for three handshakes with netty.io
    on port 80. The shared handshake loop preserves unread records between
    iterations as SSLEngineTest.handshake does with ByteBuffer.compact.
37. SslProvider.IsOptionSupported delegates both native providers to
    OpenSsl.IsOptionSupported as in Netty PR 13145. Check availability
    before advertising USE_TASKS. Keep the native export check for the
    optional private key callbacks on the dynamically loaded CLR backend.
    OpenSslTest.IsOptionSupported is a CLR regression test for the query.
38. TLS_FALSE_START defaults to false and is stored by both client and
    server contexts. The supported backend in this port is BoringSSL.
    Netty PR 10994 removed the engine mode change introduced in PR 10981.
    The pinned tag retains the field and query without consuming the value
    in the engine. Do not infer early application writes from the query.
    The tag has no direct TLS_FALSE_START test. CLR regression tests check
    option support and context snapshots across builder reuse. The extra
    constructor argument changes the OpenSslClientContext arity match.
39. IOpenSslCertificateCompressionAlgorithm and ZlibCertificateCompressionAlgorithm
    follow Netty PRs 12012, 17548 and 18131. ZLibStream owns the compression
    buffer. Limit decompression to the advertised 24-bit length and probe for
    excess output. Keep the final input byte separate to detect trailing data
    despite read-ahead. Reject FDICT and map invalid data to InvalidDataException.
    The seven Java tests include a dictionary stream generated by Java Deflater.
    An additional CLR test checks a complete and a truncated Java stream.
    Native registration and default TLS negotiation remain separate work.
40. OpenSslCertificateCompressionConfig snapshots registrations in order.
    IEnumerable supplies the Java iterator. AlgorithmMode is a non-nullable
    enum. Empty configurations and duplicate registrations survive Build().
    Two CLR builder tests cover the snapshot, order and null algorithm.
    They do not replace the 18 OpenSslCertificateCompressionTest cases.
    The option, native callbacks and handshake tests remain pending.
41. SSLContext.AddCertificateCompressionAlgorithm follows netty-tcnative
    2.0.85.Final sslcontext.c and cert_compress.c. Keep callback delegates
    alive in ContextState for the lifetime of SSL_CTX. Register only the
    requested directions and accept the upstream IDs 1, 2 and 3. Copy the
    callback input, reject null results or mismatched decompression lengths
    and return zero on exceptions. CBB_add_bytes and CRYPTO_BUFFER_new copy
    the output directly into BoringSSL-owned storage.
42. CERTIFICATE_COMPRESSION_ALGORITHMS applies to both OpenSSL providers.
    ReferenceCountedOpenSslContext defaults to zlib in both directions on
    BoringSSL. Check the side-specific disableExtensions property for the
    exact compress_certificate token only when no configuration was supplied.
    An explicit empty configuration disables registration. Resolve each
    callback through OpenSslEngineMap. The CLR cipher and client-auth tests
    now construct full engines so these callbacks see the negotiated session.
43. OpenSslCertificateCompressionTest covers all 18 methods in the pinned
    tag over LocalChannel. Observe handshake completion on both sides with
    the upstream five-second waits. Use AuthenticationException for handshake
    failures and keep the certificate and key alive through teardown.
    Seventeen cases require BoringSSL. The remaining case checks rejection
    on stock OpenSSL. The priority tests use the original padded test
    algorithms for the zlib, Brotli and Zstandard IDs. Only zlib is built in.
44. OpenSslCredentialBuilder.ForX509 follows Netty PR 15919. Clone the
    chain and trust anchor ID, parse the key and certificates through BIOs
    and release temporary handles after set1 copies or retains the inputs.
    The CLR stores X509 pointers in SSL.X509Chain. Encode those as DER and
    build temporary CRYPTO_BUFFERs for SSL_CREDENTIAL_set1_cert_chain.
    SafeHandle owns the native reference and DefaultOpenSslCredential
    tracks the managed reference count. The upstream all-options test uses
    AsnWriter for DER. CLR checks cover final release and stock OpenSSL.
    Only the public X.509 builder path is covered here.
45. ReferenceCountedOpenSslEngine.AddCredential follows Netty PR 16979.
    Validate the engine state and pointer before retaining, balance a failed
    native add and release all retained credentials before SSL_free.
    AddCredentialRetainsAndShutdownReleases checks the original 1, 2, 1
    reference counts on a BoringSSL server engine.
46. SslContextBuilder.AddCredential keeps a borrowed reference until Build.
    Forward credentials to both OpenSSL providers on client and server,
    reject JDK at Build and bind ordered credential identities to the server
    session ID context. SSL_CTX_add1_credential owns a native reference.
    Release managed references after freeing the context and session cache.
    Port the JDK rejection test and check CLR lifetime and session identity.
47. SslContextBuilder.AddCredentials validates the entire input before
    appending in order. Snapshot IEnumerable during validation because a
    CLR enumerable may be single-pass. TestHandshakeWithMultipleCredentials
    checks TLS 1.2 and 1.3 session validity using the CLR engine handshake
    helper. The Java ByteBuffer and executor parameter matrix is not covered.
    TestServerSelectsAddedCredentialWithOpenSslProvider forces ECDSA with
    an RSA base certificate and checks the peer key algorithm by OID.
48. TestHandshakeWithMultipleCredentials now exercises Direct, Heap and
    Mixed for TLS 1.2 and 1.3. Allocate packet and application buffers from
    the session sizes, choose each Mixed allocation independently and drain
    TLS 1.3 updates. Memory has no ByteBuffer position, so the reported
    counts advance bounded ByteBuf indices. The ECDSA-only test uses Direct.
49. Complete the credential handshake matrix from checkpoint 47. Expand
    Direct, Heap and Mixed across TLS 1.2 and 1.3, inline and delegated
    execution, useTasks and useTickets (48 BoringSSL rows). As in Java,
    WrapContext applies the last two flags only to finalizer-backed OPENSSL
    contexts. The OPENSSL_REFCNT test therefore has 12 distinct input paths.
    DelayingExecutor schedules work with 0-99 ms jitter on the CLR thread
    pool and waits up to five seconds at teardown. Yield while NEED_TASK is
    pending so the handshake loop can re-enter without busy-spinning.
    An xUnit class fixture shares the RSA and ECDSA bundles as in BeforeAll.
50. TestCalculateOutNetBufSizeOverflow and TestCalculateOutNetBufSize0 now
    call the OpenSSL engine directly. The existing SSLEngineTest cases use
    JdkSslEngineTest and SslHandler. NewProviderTestParams runs both Java
    provider variants without duplicating unrelated tests in the CLR suite.
51. TestOnlySmallBufferNeededForWrap and TestNeededDstCapacityIsCorrectlyCalculated
    now use native engines after a handshake. Check a one-byte shortage,
    exact capacity and two source views sharing a single allocation.
    CLR Memory has no mutable position. EngineResult reports consumption and
    production, and the successful wrap advances the ByteBuf indices.
    All four tests in 50-51 add a referenceCounted argument for the Java
    provider subclasses, so the exact name/arity inventory misses them.
52. Port OpenSslEngineTest.java lines 721 and 727 from Netty PR 7945.
    TestCorrectlyCalculateSpaceForAlert uses NewEngine and
    TestCorrectlyCalculateSpaceForAlertJDKCompatabilityModeOff takes
    both engines from NewHandler. After CloseOutbound, require overflow
    at one byte, CLOSED on retry and exactly one encrypted record.
    Both tests have the additional provider argument from checkpoint 50.
    The two-argument inventory hit at Java line 733 points to the first
    public test. The actual helper is CheckSpaceForAlert because xUnit1024
    forbids overloading the test name.
53. OpenSslEngineTest.java:632 TestSrcsLenOverFlowCorrectlyHandled now
    runs on both native providers (extra provider parameter as in 50).
    Repeat a 1 KiB ReadOnlyMemory view 4,194,304 times in a rented array.
    Check every view still covers the same range, BUFFER_OVERFLOW and zero
    bytes consumed or produced with MaxEncryptedPacketLength minus one.
    Wrap preflights one record only in JDK compatibility mode or when
    entering the call before handshake completion. Java continues at the
    record limit solely to reject null buffers. CLR views are value types,
    so the scan can stop there. Cap additions before they overflow.
54. OpenSslEngineTest.java:938 maps to
    TestMultipleRecordsInOneBufferWithNonZeroPositionJDKCompatabilityModeOff
    with the extra provider argument from checkpoint 50. Use both engines
    from NewHandler. Wrap the same 1024 bytes twice, start at offset one
    and exclude the last byte. One unwrap consumes all supplied ciphertext
    but produces only the first record. Memory slices preserve the Java
    position and limit without copying to a zero-based buffer.
55. OpenSslEngineTest.java:1021 TestInputTooBigAndFillsUpBuffersJDKCompatabilityModeOff
    uses NewHandler on both sides and the provider argument from checkpoint 50.
    The first partial wrap succeeds. Retrying against the same destination
    reports BUFFER_OVERFLOW with zero progress. A single unwrap of the
    concatenated records must reproduce both original plaintext buffers.
    Enable SSL_MODE_ENABLE_PARTIAL_WRITE outside JDK compatibility mode
    and attempt each source once per Wrap. SSL.GetMode and SetMode use
    SSL_ctrl on OpenSSL and the exported mode functions on BoringSSL.
56. OpenSslEngineTest.java:1112 TestUnwrapFullRecordIntoBufferSizedForThePlaintext
    uses both native providers with the extra argument from checkpoint 50.
    WrapFullRecord checks that cipher overhead extends the payload beyond
    16 KiB. Unwrap must consume the whole record, preserve the original
    session application buffer size and recover every plaintext byte.
    GetPacketBufferSize follows tcnative sslMaxEncryptedLength. BoringSSL
    excludes the 1024-byte compression allowance from SSL3_RT_MAX_COMPRESSED_LENGTH.
57. OpenSslEngineTest.java:1143 and 1179 map to
    TestUnwrapFullRecordIntoTooSmallBufferReportsOverflow and
    TestUnwrapRecordLongerThanMaxRecordSizeFails with the extra provider
    argument from checkpoint 50. Check zero progress with a 16 KiB minus
    one byte destination, the expanded session size, a successful retry
    and rejection of an oversized record using only its header.
    Unwrap uses NewResultMayFinishHandshake for preflight underflow and
    overflow. The length exception includes the session application size.
