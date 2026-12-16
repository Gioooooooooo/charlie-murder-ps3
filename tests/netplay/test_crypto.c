/*
 * test_crypto.c - Monocypher, as our compilers build it, against published test vectors:
 *   X25519               RFC 7748, 5.2 (both, and the first iteration) and 6.1 (Bob's key)
 *   BLAKE2b              RFC 7693, appendix A; the first two of the reference's keyed vectors
 *   XChaCha20-Poly1305   draft-irtf-cfrg-xchacha-03, A.3.1
 * run_tests.py builds and runs it on the PC. crypto_test() needs no C library beyond memcmp, so that the
 * PS3 compile can be run as bare machine code as well.
 */
#include <stdint.h>
#include <string.h>
#include "monocypher.h"

static int nibble(char c) { return c <= '9' ? c - '0' : c - 'a' + 10; }
static int same(const uint8_t* p, const char* hex, int n)
{
    int i, bad = 0;
    for (i = 0; i < n; i++) bad |= p[i] ^ (nibble(hex[2 * i]) << 4 | nibble(hex[2 * i + 1]));
    return !bad;
}
static void bytes(uint8_t* p, const char* hex, int n)
{
    int i;
    for (i = 0; i < n; i++) p[i] = (uint8_t)(nibble(hex[2 * i]) << 4 | nibble(hex[2 * i + 1]));
}

/* 0 = everything is right, else the number of the first failed check */
int crypto_test(void)
{
    static const char text[] =
        "Ladies and Gentlemen of the class of '99: If I could offer you only one tip for the future, sunscreen would be it.";
    enum { N = sizeof(text) - 1 };
    uint8_t a[32], b[32], c[64], k[64], nonce[24], ad[12], mac[16], p[N];
    int i;

    bytes(a, "a546e36bf0527c9d3b16154b82465edd62144c0ac1fc5a18506a2244ba449ac4", 32);
    bytes(b, "e6db6867583030db3594c1a424b15f7c726624ec26b3353b10a903a6d0ab1c4c", 32);
    crypto_x25519(c, a, b);
    if (!same(c, "c3da55379de9c6908e94ea4df28d084f32eccf03491c71f754b4075577a28552", 32)) return 1;
    bytes(a, "4b66e9d4d1b4673c5ad22691957d6af5c11b6421e0ea01d42ca4169e7918ba0d", 32);
    bytes(b, "e5210f12786811d3f4b7959d0538ae2c31dbe7106fc03c3efc4cd549c715a493", 32);
    crypto_x25519(c, a, b);
    if (!same(c, "95cbde9476e8907d7aade45cb4b873f88b595a68799fa152e6f8f7647aac7957", 32)) return 2;
    for (i = 0; i < 32; i++) a[i] = i == 0 ? 9 : 0;
    crypto_x25519(c, a, a);
    if (!same(c, "422c8e7a6227d7bca1350b3e2bb7279f7897b87bb6854b783c60e80311ae3079", 32)) return 3;
    bytes(a, "5dab087e624a8a4b79e17f8b83800ee66f3bb1292618b6fd1c2f8b27ff88e0eb", 32);
    crypto_x25519_public_key(c, a);
    if (!same(c, "de9edb7d7b7dc1b4d35b61c2ece435373f8343c85b78674dadfc7e146f882b4f", 32)) return 4;

    crypto_blake2b(c, 64, (const uint8_t*)"abc", 3);
    if (!same(c, "ba80a53f981c4d0d6a2797b69f12f6e94c212f14685ac4b74b12bb6fdbffa2d1"
                 "7d87c5392aab792dc252d5de4533cc9518d38aa8dbf1925ab92386edd4009923", 64)) return 5;
    for (i = 0; i < 64; i++) k[i] = (uint8_t)i;
    crypto_blake2b_keyed(c, 64, k, 64, k, 0);
    if (!same(c, "10ebb67700b1868efb4417987acf4690ae9d972fb7a590c2f02871799aaa4786"
                 "b5e996e8f0f4eb981fc214b005f42d2ff4233499391653df7aefcbc13fc51568", 64)) return 6;
    crypto_blake2b_keyed(c, 64, k, 64, k, 1);
    if (!same(c, "961f6dd1e4dd30f63901690c512e78e4b45e4742ed197c3c5e45c549fd25f2e4"
                 "187b0bc9fe30492b16b0d0bc4ef9b0f34c7003fac09a5ef1532e69430234cebd", 64)) return 7;

    for (i = 0; i < 32; i++) k[i] = (uint8_t)(0x80 + i);
    for (i = 0; i < 24; i++) nonce[i] = (uint8_t)(0x40 + i);
    bytes(ad, "50515253c0c1c2c3c4c5c6c7", 12);
    for (i = 0; i < N; i++) p[i] = (uint8_t)text[i];
    crypto_aead_lock(p, mac, k, nonce, ad, 12, p, N);
    if (!same(p, "bd6d179d3e83d43b9576579493c0e939572a1700252bfaccbed2902c21396cbb"
                 "731c7f1b0b4aa6440bf3a82f4eda7e39ae64c6708c54c216cb96b72e1213b452"
                 "2f8c9ba40db5d945b11b69b982c1bb9e3f3fac2bc369488f76b2383565d3fff9"
                 "21f9664c97637da9768812f615c68b13b52e", N)) return 8;
    if (!same(mac, "c0875924c1c7987947deafd8780acf49", 16)) return 9;
    for (i = 0; i < 16; i++) {
        mac[i] ^= 1;
        if (crypto_aead_unlock(p, mac, k, nonce, ad, 12, p, N) == 0) return 10;
        mac[i] ^= 1;
    }
    if (crypto_aead_unlock(p, mac, k, nonce, ad, 12, p, N) != 0) return 11;
    for (i = 0; i < N; i++) if (p[i] != (uint8_t)text[i]) return 12;
    return 0;
}

#ifndef CRYPTO_TEST_NO_MAIN
#include <stdio.h>
int main(void)
{
    int r = crypto_test();
    if (r) printf("  FAIL: check %d of crypto_test()\n", r);
    return r;
}
#endif
