# VHWuWa v3.0.29 — R65 FINAL7

## Nội dung cập nhật
- Nâng gói Việt hóa PC từ R29 / resource 3.8.13 lên R65 FINAL7 / resource 3.8.17.
- Giữ nội dung tiếng Việt, chuẩn hóa proper name người/NPC theo tên EN canonical; chức danh/mô tả vẫn tiếng Việt.
- Bổ sung nhận diện và nâng cấp an toàn từ PAK public v3.0.28 / R64-R29.
- Giữ bộ font B119 10-face và Lexend 660 hiện hành.
- Hán Việt tương thích R65 chưa được phát trong bản này; không tự suy đoán hoặc tái dùng PAK cũ.

## Artifact candidate đã kiểm
- `VietHoa-WuWa-v3.0.29.zip`
- ZIP SHA-256: `4a5a2feb35d6929e669cfd5eb67b9b0168a74b78eebe8e1bb8231945a7be665a`
- ZIP bytes: `242381286`
- R65 PAK: `content/3.8.17/Vietnamese_R65_99_P.pak`
- R65 PAK SHA-256: `8b701ddef3d8150b97fc8a1f58f9622850fea295b794ef800a4ff5174d361207`
- R65 PAK bytes: `127011651`

## QA trước phát hành
- Core tests: 76/76 PASS.
- Infrastructure tests: 162/162 PASS.
- WPF build: PASS, 0 warning / 0 error trong source gate.
- R65 real-PAK smoke: PASS.
- Stock MountResource preservation: PASS.
- Font QA: PASS, gồm 10-face B119, Lexend 660, static/variable/TTC và fail-closed invalid font.
- Canonical ZIP paths: PASS; 161 file.
- ZIP byte-identical với release stage: PASS.
- Không còn `r29-release.json`, `content/3.8.13` hay `Vietnamese_R29_99_P.pak` trong candidate.
- Self-update fixture 3.0.28 → 3.0.29: PASS, gồm ready/health handshake, rollback bản mới lỗi và từ chối bad SHA.

## HOLD trước public
- Chưa tính là runtime game thật PASS. Cần nghiệm thu cài/gỡ/cập nhật trên game thật trước khi public release.
- Không upload GitHub hoặc đổi `latest` trước khi runtime QA cuối được chốt.
