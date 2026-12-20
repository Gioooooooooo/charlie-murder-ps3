/*
 * xna_crypto.c - the cryptography under Microsoft.Xna.Framework.Net: managed arrays in, Monocypher out.
 * The protocol that uses it is in xna/Xna/NetCrypto.cs and docs/NETPLAY.md.
 *
 * Monocypher 4.0.2, unmodified, is in monocypher/ with its licence:
 *   github.com/LoupVaillant/Monocypher, tag 4.0.2, commit 0d85f98c9d9b0227e42cf795cb527dff372b40a4
 *   SHA-256 monocypher.c 02174117935699d418443c75a558a287deb06ef8cf7c1adced61d9047d2f323d
 *   SHA-256 monocypher.h fcaf6ed771358bb4f40fba016f6518ae86ec02b1b877d2cc35ad92d3a26fd7b3
 *
 * Only offsets and sizes are checked here. A wrong one is a mistake of the caller, not of a packet,
 * and throws as an array access would.
 */
#include "xna_crypto.h"
#include "monocypher.h"

#define KEY 32
#define TAG 16

static uint8_t* part(cil_array* a, int32_t offset, int32_t count)
{
    if (!a) cil_throw_kind(CIL_EX_NULLREF);
    if (offset < 0 || count < 0 || count > a->length || offset > a->length - count) cil_throw_kind(CIL_EX_INDEX);
    return (uint8_t*)CIL_ARRAY_DATA(a) + offset;
}

void xna_crypto_wipe(cil_array* secret)
{
    if (secret) crypto_wipe(CIL_ARRAY_DATA(secret), (size_t)secret->length);
}

/* 16 bytes, in constant time */
int32_t xna_crypto_equal(cil_array* a, int32_t a_offset, cil_array* b, int32_t b_offset)
{
    return crypto_verify16(part(a, a_offset, TAG), part(b, b_offset, TAG)) == 0;
}

void xna_crypto_public_key(cil_array* public_key, cil_array* secret)
{
    uint8_t* out = part(public_key, 0, KEY);
    crypto_x25519_public_key(out, part(secret, 0, KEY));
}

/* 0 = the other key is one of the few that give everybody the same result: refuse it */
int32_t xna_crypto_exchange(cil_array* shared, cil_array* secret, cil_array* theirs, int32_t theirs_offset)
{
    static const uint8_t zero[KEY];
    uint8_t* out = part(shared, 0, KEY);
    const uint8_t* s = part(secret, 0, KEY);
    crypto_x25519(out, s, part(theirs, theirs_offset, KEY));
    return crypto_verify32(out, zero) != 0;
}

/* keyed BLAKE2b */
void xna_crypto_hash(cil_array* hash, int32_t size, cil_array* key, cil_array* message, int32_t length)
{
    uint8_t* out = part(hash, 0, size);
    const uint8_t* k = part(key, 0, KEY);
    if (size < 1 || size > 64) cil_throw_kind(CIL_EX_ARGUMENTOUTOFRANGE);
    crypto_blake2b_keyed(out, (size_t)size, k, KEY, part(message, 0, length), (size_t)length);
}

/* The nonce is the packet's number. 24 bytes, so no key may ever see the same number twice. */
static void make_nonce(uint8_t nonce[24], int64_t counter)
{
    int i;
    memset(nonce, 0, 24);
    for (i = 0; i < 8; i++) nonce[i] = (uint8_t)((uint64_t)counter >> (8 * i));
}

/* XChaCha20-Poly1305 in place. The first `length` bytes of the packet are: `clear` bytes that stay
   readable but are authenticated, the text, 16 bytes for the tag. */
void xna_crypto_seal(cil_array* packet, int32_t clear, int32_t length, cil_array* key, int64_t counter)
{
    uint8_t nonce[24];
    uint8_t* p = part(packet, 0, length);
    const uint8_t* k = part(key, 0, KEY);
    if (clear < 0 || length < TAG || clear > length - TAG) cil_throw_kind(CIL_EX_INDEX);
    make_nonce(nonce, counter);
    crypto_aead_lock(p + clear, p + length - TAG, k, nonce, p, (size_t)clear, p + clear, (size_t)(length - TAG - clear));
}

/* 1 = genuine, and the text is readable now; 0 = the packet is not changed */
int32_t xna_crypto_open(cil_array* packet, int32_t clear, int32_t length, cil_array* key, int64_t counter)
{
    uint8_t nonce[24];
    uint8_t* p = part(packet, 0, length);
    const uint8_t* k = part(key, 0, KEY);
    if (clear < 0 || length < TAG || clear > length - TAG) return 0;
    make_nonce(nonce, counter);
    return crypto_aead_unlock(p + clear, p + length - TAG, k, nonce, p, (size_t)clear, p + clear, (size_t)(length - TAG - clear)) == 0;
}
