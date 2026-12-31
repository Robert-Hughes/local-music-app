#ifndef LOCAL_MUSIC_CORE_H
#define LOCAL_MUSIC_CORE_H
#include <stddef.h>
#include <stdint.h>
#ifdef __cplusplus
extern "C" {
#endif
typedef struct { uint8_t *data; size_t len; } lm_buffer;
typedef intptr_t (*lm_read_callback)(void *context, uint8_t *data, size_t capacity);
uint32_t lm_core_abi_version(void);
/* Returns 0 success, 1 invalid input/operation, 2 internal error. The output is
   UTF-8 JSON and must be freed once by lm_core_free_buffer_v1 on all statuses. */
int32_t lm_core_call_v1(const uint8_t *op, size_t op_len, const uint8_t *input,
                       size_t input_len, lm_buffer *output);
/* Stream metadata only, through a caller-owned reader. 0=EOF, -1=error. */
int32_t lm_core_read_flac_v1(lm_read_callback read, void *context, lm_buffer *output);
int32_t lm_core_read_opus_v1(lm_read_callback read, void *context, lm_buffer *output);
int32_t lm_core_read_id3_v1(lm_read_callback read, void *context, lm_buffer *output);
void lm_core_free_buffer_v1(lm_buffer buffer);
#ifdef __cplusplus
}
#endif
#endif
