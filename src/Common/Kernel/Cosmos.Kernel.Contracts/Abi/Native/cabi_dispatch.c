#include "cabi_dispatch.h"

/* A write is a bounded transaction; callers can retry successful short writes.
 * Copy input before invoking a service. Never retain application memory across
 * a provider callback except through validated pins. */
#define CABI_WRITE_CHUNK 1024u
static void copy_bytes(void *dst, const void *src, size_t n) {
    uint8_t *d = dst; const uint8_t *s = src;
    for (size_t i = 0; i < n; ++i) d[i] = s[i];
}
static int zero_tail(const uint64_t a[6], size_t first) {
    for (size_t i = first; i < 6; ++i) if (a[i]) return 0;
    return 1;
}
static int range_valid(const cabi_info *i, uint64_t p, size_t n) {
    return p >= i->user_min && p < i->user_end && (uint64_t)n <= i->user_end - p;
}
static int64_t pin(const cabi_provider *p, uint64_t addr, size_t n, int write, void **alias, void **cookie) {
    if (!range_valid(&p->info, addr, n)) return CABI_STATUS_INVALID_ADDRESS;
    return p->pin(p->context, addr, n, write, alias, cookie);
}
static int valid_style(const cabi_console_style *s) {
    return s->size == sizeof(*s) && s->foreground <= 0xffffffu &&
        s->background <= 0xffffffu && s->flags == 0;
}
/* Reject overlapping output records to preserve deterministic results. */
static int overlap(uint64_t a, size_t an, uint64_t b, size_t bn) {
    return an && bn && (a <= b ? b-a < an : a-b < bn);
}
static int editing_available(const cabi_provider *p) {
    return (p->info.features & CABI_FEATURE_CONSOLE_EDITING) && p->console_read_key &&
        p->console_get_cursor && p->console_set_cursor && p->console_edit_control;
}
static int valid_key(const cabi_console_key *key) {
    return key->key <= CABI_CONSOLE_KEY_MAX &&
        (key->key ? key->character == 0 : (!key->character || (key->character >= 32 && key->character <= 126)));
}
static int valid_cursor(const cabi_console_cursor *c) {
    return c->size == sizeof(*c) && c->cols && c->rows && c->cols <= INT32_MAX && c->rows <= INT32_MAX &&
        c->left < c->cols && c->top < c->rows && c->flags <= 1;
}
static int valid_info(const cabi_info *i) {
    return i->size == sizeof(*i) && i->major == CABI_MAJOR && i->minor == CABI_MINOR &&
        (i->architecture == CABI_ARCH_X64 || i->architecture == CABI_ARCH_ARM64) &&
        i->page_shift >= 12 && i->page_shift <= 16 && i->user_min != 0 && i->user_min < i->user_end;
}
int64_t cabi_dispatch(const cabi_provider *p, uint64_t number, const uint64_t a[6]) {
    if (!p || !a || !p->pin || !p->unpin || !valid_info(&p->info)) return CABI_STATUS_INVALID_ARGUMENT;
    if (number > UINT32_MAX) return CABI_STATUS_NOT_SUPPORTED;
    void *out, *out_cookie;
    int64_t status;
    switch ((uint32_t)number) {
        case CABI_CALL_ABI_QUERY: {
            if (!zero_tail(a, 2)) return CABI_STATUS_INVALID_ARGUMENT;
            if (a[1] < sizeof(cabi_info)) return CABI_STATUS_BUFFER_TOO_SMALL;
            status = pin(p, a[0], sizeof(cabi_info), 1, &out, &out_cookie);
            if (status != CABI_STATUS_OK) return status;
            cabi_info info = p->info;
            /* This dispatcher cannot establish hardware-entry conformance.
             * The trusted provider owns the advertised feature mask. */
            if (!editing_available(p)) info.features &= ~CABI_FEATURE_CONSOLE_EDITING;
            copy_bytes(out, &info, sizeof(info));
            p->unpin(p->context, out_cookie);
            return CABI_STATUS_OK;
        }
        case CABI_CALL_CLOCK_MONOTONIC: {
            if (!p->clock_monotonic) return CABI_STATUS_NOT_SUPPORTED;
            if (!zero_tail(a, 1)) return CABI_STATUS_INVALID_ARGUMENT;
            status = pin(p, a[0], sizeof(uint64_t), 1, &out, &out_cookie);
            if (status != CABI_STATUS_OK) return status;
            uint64_t value = 0;
            status = p->clock_monotonic(p->context, &value);
            if (status == CABI_STATUS_OK) copy_bytes(out, &value, sizeof(value));
            p->unpin(p->context, out_cookie);
            return status;
        }
        case CABI_CALL_CONSOLE_WRITE: {
            if (!p->console_write) return CABI_STATUS_NOT_SUPPORTED;
            if (!zero_tail(a, 4) || !a[0]) return CABI_STATUS_INVALID_ARGUMENT;
            size_t count = a[2] > CABI_WRITE_CHUNK ? CABI_WRITE_CHUNK : (size_t)a[2];
            /* Validate the declared range, even when only a prefix is consumed. */
            if (a[2] && !range_valid(&p->info, a[1], (size_t)a[2])) return CABI_STATUS_INVALID_ADDRESS;
            status = pin(p, a[3], sizeof(uint64_t), 1, &out, &out_cookie);
            if (status != CABI_STATUS_OK) return status;
            uint8_t buffer[CABI_WRITE_CHUNK];
            if (count) {
                void *input, *input_cookie;
                status = pin(p, a[1], count, 0, &input, &input_cookie);
                if (status != CABI_STATUS_OK) { p->unpin(p->context, out_cookie); return status; }
                copy_bytes(buffer, input, count);
                p->unpin(p->context, input_cookie);
            }
            uint64_t written = 0;
            /* Provider resolves the typed handle and checks write permission.
             * Provider must buffer partial UTF-8 sequences per stream. */
            status = p->console_write(p->context, a[0], buffer, count, &written);
            if (status == CABI_STATUS_OK && written > count) status = CABI_STATUS_IO_ERROR;
            if (status == CABI_STATUS_OK) copy_bytes(out, &written, sizeof(written));
            p->unpin(p->context, out_cookie);
            return status;
        }
        case CABI_CALL_HANDLE_CLOSE:
            if (!p->handle_close) return CABI_STATUS_NOT_SUPPORTED;
            if (!a[0] || !zero_tail(a, 1)) return CABI_STATUS_INVALID_ARGUMENT;
            return p->handle_close(p->context, a[0]);
        case CABI_CALL_CONSOLE_READ: {
            if (!p->console_read) return CABI_STATUS_NOT_SUPPORTED;
            if (!a[0] || !zero_tail(a, 5)) return CABI_STATUS_INVALID_ARGUMENT;
            size_t count = a[2] > CABI_WRITE_CHUNK ? CABI_WRITE_CHUNK : (size_t)a[2];
            if (a[2] && !range_valid(&p->info, a[1], (size_t)a[2])) return CABI_STATUS_INVALID_ADDRESS;
            if (overlap(a[1], count, a[4], sizeof(uint64_t))) return CABI_STATUS_INVALID_ARGUMENT;
            status = pin(p, a[4], sizeof(uint64_t), 1, &out, &out_cookie);
            if (status != CABI_STATUS_OK) return status;
            void *data = NULL, *data_cookie = NULL;
            if (count) {
                status = pin(p, a[1], count, 1, &data, &data_cookie);
                if (status != CABI_STATUS_OK) { p->unpin(p->context, out_cookie); return status; }
            }
            uint8_t buffer[CABI_WRITE_CHUNK];
            uint64_t received = 0;
            status = p->console_read(p->context, a[0], buffer, count, a[3], &received);
            if (status == CABI_STATUS_OK && received > count) status = CABI_STATUS_IO_ERROR;
            if (status == CABI_STATUS_OK) {
                if (received) copy_bytes(data, buffer, (size_t)received);
                copy_bytes(out, &received, sizeof(received));
            }
            if (count) p->unpin(p->context, data_cookie);
            p->unpin(p->context, out_cookie);
            return status;
        }
        case CABI_CALL_CONSOLE_SET_STYLE: {
            if (!p->console_set_style) return CABI_STATUS_NOT_SUPPORTED;
            if (!a[0] || !zero_tail(a, 3) || a[2] != sizeof(cabi_console_style)) return CABI_STATUS_INVALID_ARGUMENT;
            status = pin(p, a[1], sizeof(cabi_console_style), 0, &out, &out_cookie);
            if (status != CABI_STATUS_OK) return status;
            cabi_console_style style;
            copy_bytes(&style, out, sizeof(style));
            p->unpin(p->context, out_cookie);
            if (!valid_style(&style)) return CABI_STATUS_INVALID_ARGUMENT;
            return p->console_set_style(p->context, a[0], &style);
        }
        case CABI_CALL_CONSOLE_GET_STYLE: {
            if (!p->console_get_style) return CABI_STATUS_NOT_SUPPORTED;
            if (!a[0] || !zero_tail(a, 3)) return CABI_STATUS_INVALID_ARGUMENT;
            if (a[2] < sizeof(cabi_console_style)) return CABI_STATUS_BUFFER_TOO_SMALL;
            status = pin(p, a[1], sizeof(cabi_console_style), 1, &out, &out_cookie);
            if (status != CABI_STATUS_OK) return status;
            cabi_console_style style = {0};
            status = p->console_get_style(p->context, a[0], &style);
            if (status == CABI_STATUS_OK && !valid_style(&style)) status = CABI_STATUS_IO_ERROR;
            if (status == CABI_STATUS_OK) copy_bytes(out, &style, sizeof(style));
            p->unpin(p->context, out_cookie);
            return status;
        }
        case CABI_CALL_CONSOLE_CLEAR:
            if (!p->console_clear) return CABI_STATUS_NOT_SUPPORTED;
            if (!a[0] || !zero_tail(a, 1)) return CABI_STATUS_INVALID_ARGUMENT;
            return p->console_clear(p->context, a[0]);
        case CABI_CALL_CONSOLE_GET_SIZE: {
            if (!p->console_get_size) return CABI_STATUS_NOT_SUPPORTED;
            if (!a[0] || !zero_tail(a, 3) || overlap(a[1], 4, a[2], 4)) return CABI_STATUS_INVALID_ARGUMENT;
            status = pin(p, a[1], 4, 1, &out, &out_cookie);
            if (status != CABI_STATUS_OK) return status;
            void *rows_out, *rows_cookie;
            status = pin(p, a[2], 4, 1, &rows_out, &rows_cookie);
            if (status != CABI_STATUS_OK) { p->unpin(p->context, out_cookie); return status; }
            uint32_t cols = 0, rows = 0;
            status = p->console_get_size(p->context, a[0], &cols, &rows);
            if (status == CABI_STATUS_OK && (!cols || !rows)) status = CABI_STATUS_IO_ERROR;
            if (status == CABI_STATUS_OK) {
                copy_bytes(out, &cols, 4); copy_bytes(rows_out, &rows, 4);
            }
            p->unpin(p->context, rows_cookie); p->unpin(p->context, out_cookie);
            return status;
        }
        case CABI_CALL_CONSOLE_READ_KEY: {
            if (!editing_available(p)) return CABI_STATUS_NOT_SUPPORTED;
            if (!a[0] || a[2] != sizeof(cabi_console_key) || a[3] != UINT64_MAX || !zero_tail(a, 4)) return CABI_STATUS_INVALID_ARGUMENT;
            status = pin(p, a[1], sizeof(cabi_console_key), 1, &out, &out_cookie);
            if (status != CABI_STATUS_OK) return status;
            cabi_console_key key = {0};
            status = p->console_read_key(p->context, a[0], a[3], &key);
            if (status == CABI_STATUS_OK && !valid_key(&key)) status = CABI_STATUS_IO_ERROR;
            if (status == CABI_STATUS_OK) copy_bytes(out, &key, sizeof(key));
            p->unpin(p->context, out_cookie);
            return status;
        }
        case CABI_CALL_CONSOLE_GET_CURSOR: {
            if (!editing_available(p)) return CABI_STATUS_NOT_SUPPORTED;
            if (!a[0] || a[2] != sizeof(cabi_console_cursor) || !zero_tail(a, 3)) return CABI_STATUS_INVALID_ARGUMENT;
            status = pin(p, a[1], sizeof(cabi_console_cursor), 1, &out, &out_cookie);
            if (status != CABI_STATUS_OK) return status;
            cabi_console_cursor cursor = {0};
            status = p->console_get_cursor(p->context, a[0], &cursor);
            if (status == CABI_STATUS_OK && !valid_cursor(&cursor)) status = CABI_STATUS_IO_ERROR;
            if (status == CABI_STATUS_OK) copy_bytes(out, &cursor, sizeof(cursor));
            p->unpin(p->context, out_cookie);
            return status;
        }
        case CABI_CALL_CONSOLE_SET_CURSOR:
            if (!editing_available(p)) return CABI_STATUS_NOT_SUPPORTED;
            if (!a[0] || a[1] > INT32_MAX || a[2] > INT32_MAX || !zero_tail(a, 3)) return CABI_STATUS_INVALID_ARGUMENT;
            return p->console_set_cursor(p->context, a[0], (uint32_t)a[1], (uint32_t)a[2]);
        case CABI_CALL_CONSOLE_EDIT_CONTROL:
            if (!editing_available(p)) return CABI_STATUS_NOT_SUPPORTED;
            if (!a[0] || a[1] > CABI_CONSOLE_EDIT_MAX || !zero_tail(a, 2)) return CABI_STATUS_INVALID_ARGUMENT;
            return p->console_edit_control(p->context, a[0], (uint32_t)a[1]);
        case CABI_CALL_PROCESS_GET_ID: {
            if (!p->process_get_id) return CABI_STATUS_NOT_SUPPORTED;
            if (!zero_tail(a, 1)) return CABI_STATUS_INVALID_ARGUMENT;
            status = pin(p, a[0], 8, 1, &out, &out_cookie);
            if (status != CABI_STATUS_OK) return status;
            uint64_t pid = 0;
            status = p->process_get_id(p->context, &pid);
            if (status == CABI_STATUS_OK && !pid) status = CABI_STATUS_IO_ERROR;
            if (status == CABI_STATUS_OK) copy_bytes(out, &pid, 8);
            p->unpin(p->context, out_cookie);
            return status;
        }
        case CABI_CALL_PROCESS_SPAWN: {
            if (!p->process_spawn) return CABI_STATUS_NOT_SUPPORTED;
            if (!zero_tail(a, 3) || a[1] <= sizeof(cabi_spawn_header) ||
                a[1] > CABI_SPAWN_MAX_BYTES || overlap(a[0], (size_t)a[1], a[2], 8))
                return CABI_STATUS_INVALID_ARGUMENT;
            status = pin(p, a[2], 8, 1, &out, &out_cookie);
            if (status != CABI_STATUS_OK) return status;
            void *input, *input_cookie;
            status = pin(p, a[0], (size_t)a[1], 0, &input, &input_cookie);
            if (status != CABI_STATUS_OK) { p->unpin(p->context, out_cookie); return status; }
            cabi_spawn_header h;
            uint8_t bytes[CABI_SPAWN_MAX_BYTES-sizeof(h)];
            size_t n = (size_t)a[1]-sizeof(h);
            copy_bytes(&h, input, sizeof(h));
            copy_bytes(bytes, (const uint8_t *)input+sizeof(h), n);
            p->unpin(p->context, input_cookie);
            uint64_t child = 0;
            status = cabi_spawn_valid(&h, bytes, n) ?
                p->process_spawn(p->context, &h, bytes, n, &child) : CABI_STATUS_INVALID_ARGUMENT;
            if (status == CABI_STATUS_OK && !child) status = CABI_STATUS_IO_ERROR;
            if (status == CABI_STATUS_OK) copy_bytes(out, &child, 8);
            p->unpin(p->context, out_cookie);
            return status;
        }
        case CABI_CALL_PROCESS_WAIT: {
            if (!p->process_wait) return CABI_STATUS_NOT_SUPPORTED;
            if (!a[0] || !zero_tail(a, 4)) return CABI_STATUS_INVALID_ARGUMENT;
            if (a[3] < sizeof(cabi_wait_result)) return CABI_STATUS_BUFFER_TOO_SMALL;
            status = pin(p, a[2], sizeof(cabi_wait_result), 1, &out, &out_cookie);
            if (status != CABI_STATUS_OK) return status;
            cabi_wait_result result = {0};
            status = p->process_wait(p->context, a[0], a[1], &result);
            if (status == CABI_STATUS_OK && !cabi_wait_valid(&result)) status = CABI_STATUS_IO_ERROR;
            if (status == CABI_STATUS_OK) copy_bytes(out, &result, sizeof(result));
            p->unpin(p->context, out_cookie);
            return status;
        }
        case CABI_CALL_PROCESS_EXIT: {
            if (!p->process_exit) return CABI_STATUS_NOT_SUPPORTED;
            int32_t code = (int32_t)(uint32_t)a[0];
            if (!zero_tail(a, 1) || a[0] != (uint64_t)(int64_t)code) return CABI_STATUS_INVALID_ARGUMENT;
            status = p->process_exit(p->context, code);
            /* OK must never return: returning it would let user code resume. */
            return status == CABI_STATUS_OK ? CABI_STATUS_IO_ERROR : status;
        }
        default: return CABI_STATUS_NOT_SUPPORTED;
    }
}
