/*
 * xna_crypto.h - C side of the cryptography imports (xna/Xna/NetCrypto.cs). See xna_crypto.c.
 */
#ifndef XNA_CRYPTO_H
#define XNA_CRYPTO_H

#include <stdint.h>
#include "cil_runtime.h"

void xna_crypto_wipe(cil_array* secret);
int32_t xna_crypto_equal(cil_array* a, int32_t a_offset, cil_array* b, int32_t b_offset);
void xna_crypto_public_key(cil_array* public_key, cil_array* secret);
int32_t xna_crypto_exchange(cil_array* shared, cil_array* secret, cil_array* theirs, int32_t theirs_offset);
void xna_crypto_hash(cil_array* hash, int32_t size, cil_array* key, cil_array* message, int32_t length);
void xna_crypto_seal(cil_array* packet, int32_t clear, int32_t length, cil_array* key, int64_t counter);
int32_t xna_crypto_open(cil_array* packet, int32_t clear, int32_t length, cil_array* key, int64_t counter);

#endif /* XNA_CRYPTO_H */
