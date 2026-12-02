#pragma once

#include <stdint.h>

#ifdef QOBEAR_CORE_EXPORTS
#define QOBEAR_API __declspec(dllexport)
#else
#define QOBEAR_API __declspec(dllimport)
#endif

#ifdef __cplusplus
extern "C" {
#endif

typedef void(__stdcall* qobear_event_cb)(void* ctx, const char* name, int32_t is_error);
typedef void(__stdcall* qobear_log_cb)(void* ctx, const char* line);
typedef void(__stdcall* qobear_traffic_cb)(void* ctx, int64_t bytes_out, int64_t bytes_in);
typedef void(__stdcall* qobear_tunnel_ready_cb)(
    void* ctx,
    uint32_t if_index,
    uint64_t if_luid,
    const char* vpn_ipv4,
    const char* vpn_ipv6,
    int32_t mtu);

struct qobear_callbacks {
    void* ctx;
    qobear_event_cb on_event;
    qobear_log_cb on_log;
    qobear_traffic_cb on_traffic;
    qobear_tunnel_ready_cb on_tunnel_ready;
};

QOBEAR_API int32_t __stdcall qobear_api_version(void);

QOBEAR_API int32_t __stdcall qobear_evaluate_config(
    const char* ovpn_utf8,
    char* err_buf,
    int32_t err_cap);

QOBEAR_API int64_t __stdcall qobear_client_create(void);

QOBEAR_API void __stdcall qobear_client_stop(int64_t handle);

QOBEAR_API void __stdcall qobear_client_release(int64_t handle);

QOBEAR_API int32_t __stdcall qobear_client_connect(
    int64_t handle,
    const char* ovpn_utf8,
    const char* username_utf8,
    const char* password_utf8,
    int32_t proxy_mode,
    uint32_t phys_if_index,
    const qobear_callbacks* callbacks,
    char* err_buf,
    int32_t err_cap);

QOBEAR_API int32_t __stdcall qobear_client_probe_handshake(
    int64_t handle,
    const char* ovpn_utf8,
    int32_t timeout_sec,
    char* out_buf,
    int32_t out_cap);

QOBEAR_API int32_t __stdcall qobear_client_verify_creds(
    int64_t handle,
    const char* ovpn_utf8,
    const char* username_utf8,
    const char* password_utf8,
    int32_t timeout_sec,
    char* out_buf,
    int32_t out_cap);

QOBEAR_API int32_t __stdcall qobear_get_physical_route(
    uint32_t* out_if_index,
    uint64_t* out_if_luid,
    char* out_next_hop_v4,
    int32_t hop_cap,
    char* out_local_ip_v4,
    int32_t ip_cap);

QOBEAR_API int32_t __stdcall qobear_net_configure_tunnel(
    uint64_t tun_luid,
    uint32_t metric,
    int32_t proxy_mode);

QOBEAR_API int32_t __stdcall qobear_net_install_bypass_routes(
    uint64_t phys_luid,
    const char* next_hop_v4,
    const char* newline_separated_cidrs);

QOBEAR_API void __stdcall qobear_net_clear_routes(void);

QOBEAR_API void __stdcall qobear_net_flush_dns(void);

#ifdef __cplusplus
}
#endif
