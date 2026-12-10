// Fundo "ondas de feltro com dither ordenado" da mesa e do lobby (docs/05 §3.2, M3-T9).
//
// Único shader do MVP. Tudo o que muda entre telas e temas entra por uniform: o tema de mesa
// (docs/05 §2.2) troca só uColorDeep/Mid/Hi. Custo-alvo: <= 3 ms de GPU por frame (docs/05 §7):
// sem loops, sem texturas, 5 senos + 1 atan por fragmento.
//
// Coordenadas: FlutterFragCoord() está no espaço local do canvas (dp, já com o devicePixelRatio
// aplicado pelo Flutter). Por isso uSize vem em dp e uPixel = 1 ap em dp (artScale / dpr): a
// grade do shader cai exatamente na grade física de artScale px dos sprites (docs/05 §2.4).
//
// A ORDEM dos uniforms é o contrato com felt_background.dart (setFloat por índice). Não reordene.
#include <flutter/runtime_effect.glsl>

uniform vec2 uSize;        // 0, 1   tamanho da área em dp
uniform float uTime;       // 2      segundos (congelado com "Reduzir movimento"/background)
uniform float uPixel;      // 3      1 ap em dp
uniform float uIntensity;  // 4      0..1 (mesa 0,35; lobby 0,25)
uniform float uVignette;   // 5      força da vinheta (0,55)
uniform float uPulse;      // 6      0..1 flash de evento
uniform vec3 uColorDeep;   // 7..9   tom 1 do tema
uniform vec3 uColorMid;    // 10..12 tom 2 do tema
uniform vec3 uColorHi;     // 13..15 tom 3 do tema
uniform vec3 uPulseColor;  // 16..18 crimson800 ou gold700

out vec4 fragColor;

// Dither ordenado 4x4 sem arrays (o GLSL do Flutter não aceita array constante). Retorna 0..1.
float bayer2(vec2 a) {
  a = floor(a);
  return fract(dot(a, vec2(0.5, a.y * 0.75)));
}

float bayer4(vec2 a) {
  return bayer2(0.5 * a) * 0.25 + bayer2(a);
}

void main() {
  // Grade de pixel de arte: um valor por ap, igual em todos os pixels físicos do ap.
  vec2 cell = floor(FlutterFragCoord().xy / uPixel);
  vec2 uv = (cell * uPixel - 0.5 * uSize) / uSize.y;
  float t = uTime * 0.06;  // muito lento
  float r = length(uv);
  // Torção leve (não é espiral psicodélica).
  float a = atan(uv.y, uv.x) + 0.35 * sin(r * 2.2 - t);
  float w = sin(r * 7.0 - t * 2.0 + sin(a * 2.0 + t) * 0.8)
          + 0.5 * sin(uv.x * 5.0 + t * 1.3);
  w = 0.5 + 0.5 * (w / 1.5) * uIntensity;  // 0..1 com amplitude contida
  // 3 tons + dither ordenado: q é 0, 1, 2 ou 3.
  float q = floor(w * 3.0 + bayer4(cell));
  vec3 col = q < 1.0 ? uColorDeep : (q < 2.0 ? uColorMid : uColorHi);
  float vig = smoothstep(0.35, 1.05, r) * uVignette;
  col = mix(col, vec3(0.039, 0.059, 0.055), vig);            // abyss #0A0F0E
  col = mix(col, uPulseColor, uPulse * (0.4 + 0.6 * vig));   // flash puxado para as bordas
  fragColor = vec4(col, 1.0);
}
