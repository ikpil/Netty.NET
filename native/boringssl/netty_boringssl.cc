// Compatibility entry points for the pinned BoringSSL build. Keep libssl and
// libcrypto in one module so no objects cross the system OpenSSL boundary.
#include <openssl/ssl.h>
#include <openssl/stack.h>

extern "C" {

OPENSSL_EXPORT int netty_boringssl_abi() {
    return 1;
}

OPENSSL_EXPORT int CRYPTO_get_ex_new_index(int type, long arg, void *data, void *, void *, void *) {
    return type == 0 ? SSL_get_ex_new_index(arg, data, nullptr, nullptr, nullptr)
                     : SSL_CTX_get_ex_new_index(arg, data, nullptr, nullptr, nullptr);
}

OPENSSL_EXPORT void OPENSSL_sk_pop_free(OPENSSL_STACK *stack, OPENSSL_sk_free_func release) {
    if (stack != nullptr) {
        while (OPENSSL_sk_num(stack) != 0) {
            release(OPENSSL_sk_pop(stack));
        }
        OPENSSL_sk_free(stack);
    }
}

OPENSSL_EXPORT long SSL_CTX_ctrl(SSL_CTX *ctx, int command, long value, void *arg) {
    switch (command) {
        case 33: return SSL_CTX_set_mode(ctx, value);
        case 42: return SSL_CTX_sess_set_cache_size(ctx, value);
        case 43: return SSL_CTX_sess_get_cache_size(ctx);
        case 44: return SSL_CTX_set_session_cache_mode(ctx, value);
        case 45: return SSL_CTX_get_session_cache_mode(ctx);
        case 64: return SSL_CTX_set_tlsext_status_arg(ctx, arg);
        case 92: return SSL_CTX_set1_groups_list(ctx, static_cast<const char *>(arg));
        default: return 0;
    }
}

OPENSSL_EXPORT long SSL_CTX_callback_ctrl(SSL_CTX *ctx, int command, int (*callback)(SSL *, void *)) {
    return command == 63 ? SSL_CTX_set_tlsext_status_cb(ctx, callback) : 0;
}

OPENSSL_EXPORT long SSL_ctrl(SSL *ssl, int command, long value, void *arg) {
    switch (command) {
        case 55: return SSL_set_tlsext_host_name(ssl, static_cast<const char *>(arg));
        case 65: return SSL_set_tlsext_status_type(ssl, value);
        case 70: return SSL_get_tlsext_status_ocsp_resp(ssl, static_cast<const uint8_t **>(arg));
        case 71: return SSL_set_tlsext_status_ocsp_resp(ssl, static_cast<uint8_t *>(arg), value);
        case 88: return SSL_clear_chain_certs(ssl);
        case 89: return SSL_add1_chain_cert(ssl, static_cast<X509 *>(arg));
        case 98: return SSL_set1_sigalgs_list(ssl, static_cast<const char *>(arg));
        case 103: return SSL_get0_certificate_types(ssl, static_cast<const uint8_t **>(arg));
        case 115: return SSL_get0_chain_certs(ssl, static_cast<STACK_OF(X509) **>(arg));
        default: return 0;
    }
}

OPENSSL_EXPORT const char *SSL_get0_group_name(const SSL *ssl) {
    return SSL_get_group_name(SSL_get_group_id(ssl));
}

OPENSSL_EXPORT SSL_CTX *netty_SSL_CTX_new(const SSL_METHOD *method) {
    SSL_CTX *ctx = SSL_CTX_new(method);
    if (ctx != nullptr && (!SSL_CTX_set_min_proto_version(ctx, TLS1_VERSION) ||
                           !SSL_CTX_set_max_proto_version(ctx, TLS1_3_VERSION))) {
        SSL_CTX_free(ctx);
        return nullptr;
    }
    return ctx;
}

} // extern "C"
