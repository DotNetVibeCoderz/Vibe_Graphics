# Blitz.Net marketing kit

Everything needed to announce and promote **Blitz.Net 1.0**: visuals, copy in English and Bahasa Indonesia, and the brand guide.
*Semua bahan untuk mengumumkan dan mempromosikan **Blitz.Net 1.0**: visual, copy dalam bahasa Inggris dan Bahasa Indonesia, serta panduan brand.*

![Launch banner](images/launch-banner-en.jpg)

## Contents · Isi

| | English | Bahasa Indonesia |
|---|---|---|
| Press release · Siaran pers | [en/press-release.md](en/press-release.md) | [id/press-release.md](id/press-release.md) |
| Launch blog post · Artikel peluncuran | [en/launch-blog.md](en/launch-blog.md) | [id/launch-blog.md](id/launch-blog.md) |
| Social media posts · Unggahan media sosial | [en/social-posts.md](en/social-posts.md) | [id/social-posts.md](id/social-posts.md) |
| One-pager / fact sheet | [en/one-pager.md](en/one-pager.md) | [id/one-pager.md](id/one-pager.md) |
| Brand guide · Panduan brand | [brand-guide.md](brand-guide.md) | [brand-guide.md](brand-guide.md#bahasa-indonesia) |

## Visuals · Visual

All visuals exist in `-en` and `-id` versions. *Semua visual tersedia dalam versi `-en` dan `-id`.*

| File | Size | Use for · Dipakai untuk |
|---|---|---|
| `images/launch-banner-*.jpg` | 1600×900 | website hero, X/Twitter, LinkedIn, YouTube community, press |
| `images/og-card-*.jpg` | 1200×630 | link previews (Open Graph), GitHub social preview, Facebook |
| `images/square-*.jpg` | 1080×1080 | Instagram, LinkedIn, Facebook feed |
| `images/feature-01…06-*-*.jpg` | 1080×1080 | carousel: editor, GPU + GI, visual scripting, shader graph, mobile, world building |
| `images/blog-header-*.jpg` | 1600×700 | blog / Medium / dev.to header |
| `art/*.jpg` | 1536×1024, 1024×1024 | text-free key art for your own layouts |

| | |
|---|---|
| ![OG card](images/og-card-en.jpg) | ![Square](images/square-id.jpg) |
| ![Feature: editor](images/feature-01-editor-en.jpg) | ![Feature: GPU](images/feature-02-gpu-id.jpg) |

### How the visuals were made · Cara visual dibuat

- **Key art** (`art/`) was generated with GPT Image Flare through the rodin MCP server. It was prompted for text-free, original pixel-art scenes in the brand palette, and checked so that no character resembles an existing game's characters.
- **Banners and cards** were composed from that key art, the real product screenshots in `docs/images/`, the official icon, and the brand fonts. All product UI shown is genuine, and all text is typeset, not AI-generated.
- To change copy or regenerate the visuals, edit and run `compose.py` (in this folder). It needs Python 3 and Pillow.

## Before publishing · Sebelum dipublikasikan

- [ ] Confirm the release is live on NuGet (`Blitz.Net` 1.0.0) and on GitHub (tag `blitznet-v1.0.0`).
- [ ] Approve or replace the **draft quote** in the press release. It is written for Kang Fadhil but must not be published until he approves it.
- [ ] Fill in the press contact placeholders.
- [ ] Set `images/og-card-en.jpg` as the GitHub repository's social preview (Settings → Social preview).

---

Made by Gravicode Studios, led by Kang Fadhil · *Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil*
