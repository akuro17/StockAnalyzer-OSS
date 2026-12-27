#!/usr/bin/env python3
"""
Deterministic staging builder and post-build SEO validator for StockAnalyzer-OSS GitHub Pages (Material for MkDocs).

Modes:
  stage       Stages README.md -> index.md, root docs, and docs/** into site_docs/, converts GFM alerts,
              deterministically splits Markdown files > 95 KiB at ## / ### boundaries outside code fences
              and tables, injects unique SEO frontmatter, and validates 0 broken relative links.
  postprocess Injects loading="lazy" onto <img> tags in built HTML and validates sitemap.xml, canonicals,
              unique meta descriptions, valid JSON-LD (no '{{' placeholders), and SEC004_IDENTITY compliance.
"""

from __future__ import annotations

import argparse
import html
import json
import os
import posixpath
import re
import shutil
import sys
from pathlib import Path
from typing import Dict, List, Optional, Set, Tuple

MAX_CHUNK_BYTES = 97_280  # 95 KiB target ceiling per split Markdown file
IMAGE_EXTENSIONS = {".png", ".webp", ".jpg", ".jpeg", ".svg", ".gif", ".ico"}

LINK_RE = re.compile(r"(!?)\[([^\]]*)\]\(([^)\s]+(?:\s+\"[^\"]*\")?)\)")
FENCE_RE = re.compile(r"^(\s*)(`{3,}|~{3,})")
HEADING_RE = re.compile(r"^(#{1,6})\s+(.*?)\s*$")
HTML_ANCHOR_RE = re.compile(r'<a\s+id=["\']([^"\']+)["\']\s*>', re.IGNORECASE)
GFM_ALERT_RE = re.compile(r"^>\s*\[!(NOTE|TIP|IMPORTANT|WARNING|CAUTION)\]\s*$", re.IGNORECASE)

ALERT_MAP = {
    "NOTE": "note",
    "TIP": "tip",
    "IMPORTANT": "info",
    "WARNING": "warning",
    "CAUTION": "danger",
}

HANDLE_PREFIX_RE = re.compile("akuro17"[:5], re.IGNORECASE)
AUTH_HANDLE_RE = re.compile(r"akuro17", re.IGNORECASE)


def slugify_heading(text: str, used: Dict[str, int]) -> str:
    clean = re.sub(r"`([^`]+)`", r"\1", text)
    clean = re.sub(r"\[([^\]]+)\]\([^)]+\)", r"\1", clean)
    clean = clean.strip().lower()
    clean = re.sub(r"[^\w\s-]", "", clean, flags=re.UNICODE)
    clean = re.sub(r"\s+", "-", clean).strip("-")
    if not clean:
        clean = "section"
    if clean not in used:
        used[clean] = 0
        return clean
    used[clean] += 1
    return f"{clean}-{used[clean]}"


def convert_oss_doc_text(text: str, oss_rel_path: str) -> str:
    result = text.replace("docs/ja/API_SPECIFICATION.md", "docs/API_SPECIFICATION.md")
    result = re.sub(r"\]\(((?:\.\./)*)ja/API_SPECIFICATION\.md", r"](\1API_SPECIFICATION.md", result)
    if oss_rel_path == "docs/API_SPECIFICATION.md":
        result = result.replace("](../SKILL/formula_code_reference_policy.md#", "](formula_code_reference_policy.md#")
        result = result.replace("](../MCP", "](MCP")
    if oss_rel_path == "docs/indicators_formulas.md":
        result = result.replace("](SKILL/formula_code_reference_policy.md#", "](formula_code_reference_policy.md#")
    result = result.replace("docs/Github/", "docs/")
    result = result.replace("../Github/", "../")
    if oss_rel_path.startswith("docs/") and "/" not in oss_rel_path[5:]:
        result = result.replace("](Github/", "](")
    result = result.replace("docs/OSS/", "docs/ReferenceManual/")
    return result


def convert_gfm_alerts(text: str) -> str:
    lines = text.split("\n")
    out: List[str] = []
    fence_char: Optional[str] = None
    fence_len = 0
    i = 0
    n = len(lines)
    while i < n:
        line = lines[i]
        fm = FENCE_RE.match(line)
        if fm:
            marker = fm.group(2)
            if fence_char is None:
                fence_char, fence_len = marker[0], len(marker)
            elif marker[0] == fence_char and len(marker) >= fence_len and line.strip() == marker:
                fence_char, fence_len = None, 0
            out.append(line)
            i += 1
            continue
        if fence_char is not None:
            out.append(line)
            i += 1
            continue

        am = GFM_ALERT_RE.match(line.strip())
        if am:
            kind = ALERT_MAP[am.group(1).upper()]
            out.append(f"!!! {kind}")
            i += 1
            while i < n and lines[i].lstrip().startswith(">"):
                body_line = lines[i].lstrip()[1:]
                if body_line.startswith(" "):
                    body_line = body_line[1:]
                out.append(f"    {body_line}" if body_line else "")
                i += 1
            out.append("")
            continue

        out.append(line)
        i += 1
    return "\n".join(out)


def parse_atomic_blocks(lines: List[str]) -> List[List[str]]:
    """Group lines into atomic units so fenced code blocks and Markdown tables are never split."""
    blocks: List[List[str]] = []
    i = 0
    n = len(lines)
    while i < n:
        line = lines[i]
        fm = FENCE_RE.match(line)
        if fm:
            marker = fm.group(2)
            fchar, flen = marker[0], len(marker)
            block = [line]
            i += 1
            while i < n:
                block.append(lines[i])
                end_m = FENCE_RE.match(lines[i])
                if end_m and end_m.group(2)[0] == fchar and len(end_m.group(2)) >= flen and lines[i].strip() == end_m.group(2):
                    i += 1
                    break
                i += 1
            blocks.append(block)
            continue

        if line.lstrip().startswith("|"):
            block = [line]
            i += 1
            while i < n and lines[i].lstrip().startswith("|"):
                block.append(lines[i])
                i += 1
            blocks.append(block)
            continue

        blocks.append([line])
        i += 1
    return blocks


def split_blocks_by_heading(blocks: List[List[str]], level: int) -> Tuple[List[List[str]], List[Tuple[str, List[List[str]]]]]:
    prefix = "#" * level + " "
    preamble: List[List[str]] = []
    sections: List[Tuple[str, List[List[str]]]] = []
    cur_title: Optional[str] = None
    cur_blocks: List[List[str]] = []

    for blk in blocks:
        if len(blk) == 1 and blk[0].startswith(prefix) and not blk[0].startswith("#" * (level + 1)):
            if cur_title is not None:
                sections.append((cur_title, cur_blocks))
            cur_title = blk[0][len(prefix):].strip()
            cur_blocks = [blk]
        else:
            if cur_title is None:
                preamble.append(blk)
            else:
                cur_blocks.append(blk)
    if cur_title is not None:
        sections.append((cur_title, cur_blocks))
    return preamble, sections


def blocks_text(blocks: List[List[str]]) -> str:
    return "\n".join(line for blk in blocks for line in blk)


def register_anchors(text: str, rel_posix: str, anchor_map: Dict[str, str]) -> None:
    used: Dict[str, int] = {}
    fence_char: Optional[str] = None
    fence_len = 0
    for line in text.split("\n"):
        fm = FENCE_RE.match(line)
        if fm:
            marker = fm.group(2)
            if fence_char is None:
                fence_char, fence_len = marker[0], len(marker)
            elif marker[0] == fence_char and len(marker) >= fence_len and line.strip() == marker:
                fence_char, fence_len = None, 0
            continue
        if fence_char is not None:
            continue
        hm = HEADING_RE.match(line)
        if hm:
            slug = slugify_heading(hm.group(2), used)
            anchor_map.setdefault(slug, rel_posix)
        for am in HTML_ANCHOR_RE.finditer(line):
            anchor_map.setdefault(am.group(1), rel_posix)


def split_large_markdown(rel_posix: str, text: str) -> Tuple[Dict[str, str], Dict[str, str]]:
    """
    Split a Markdown document > MAX_CHUNK_BYTES into <= MAX_CHUNK_BYTES chunks under <stem>/*.md,
    retaining <rel_posix> as the index page and returning (files_dict, anchor_to_chunk_rel).
    """
    lines = text.split("\n")
    blocks = parse_atomic_blocks(lines)

    doc_title = rel_posix
    for blk in blocks:
        if len(blk) == 1 and blk[0].startswith("# "):
            doc_title = blk[0][2:].strip()
            break

    preamble, h2_sections = split_blocks_by_heading(blocks, level=2)
    if not h2_sections:
        # Fallback: split at ### headings if file only uses H3 under H1
        preamble, h2_sections = split_blocks_by_heading(blocks, level=3)
    if not h2_sections:
        anchor_map: Dict[str, str] = {}
        register_anchors(text, rel_posix, anchor_map)
        return {rel_posix: text}, anchor_map

    # Expand any oversized ## section at ### boundaries (subsection fallback)
    atomic_units: List[Tuple[str, List[List[str]]]] = []
    for title, sec_blocks in h2_sections:
        sec_bytes = len(blocks_text(sec_blocks).encode("utf-8"))
        if sec_bytes <= MAX_CHUNK_BYTES:
            atomic_units.append((title, sec_blocks))
            continue

        sec_pre, h3_subs = split_blocks_by_heading(sec_blocks, level=3)
        if not h3_subs:
            atomic_units.append((title, sec_blocks))
            continue

        first_blocks = list(sec_pre) + list(h3_subs[0][1])
        atomic_units.append((f"{title} — {h3_subs[0][0]}", first_blocks))
        for sub_title, sub_blocks in h3_subs[1:]:
            promoted = [[f"## {title} (cont.): {sub_title}"]] + sub_blocks[1:]
            atomic_units.append((f"{title} — {sub_title}", promoted))

    # Greedy bin packing <= MAX_CHUNK_BYTES (reserving 4 KiB for H1 + nav header/footer)
    budget = MAX_CHUNK_BYTES - 4096
    chunks: List[Tuple[str, List[List[str]]]] = []
    cur_titles: List[str] = []
    cur_blocks: List[List[str]] = []
    cur_bytes = 0

    for u_title, u_blocks in atomic_units:
        u_bytes = len(blocks_text(u_blocks).encode("utf-8")) + 2
        if cur_blocks and (cur_bytes + u_bytes > budget):
            chunks.append((cur_titles[0], cur_blocks))
            cur_titles = [u_title]
            cur_blocks = list(u_blocks)
            cur_bytes = u_bytes
        else:
            cur_titles.append(u_title)
            cur_blocks.extend(u_blocks)
            cur_bytes += u_bytes
    if cur_blocks:
        chunks.append((cur_titles[0], cur_blocks))

    stem_dir = rel_posix[:-3]  # strip .md
    parent_rel = f"../{posixpath.basename(rel_posix)}"
    files_out: Dict[str, str] = {}
    anchor_map: Dict[str, str] = {}
    index_links: List[str] = []

    for idx, (c_title, c_blocks) in enumerate(chunks, start=1):
        part_name = f"part_{idx:02d}.md"
        part_rel = f"{stem_dir}/{part_name}"
        header = (
            f"# {doc_title} — Part {idx}: {c_title}\n\n"
            f"> Parent Index: [{doc_title}]({parent_rel})\n\n"
        )
        body = blocks_text(c_blocks).strip("\n")
        footer = f"\n\n---\n\n> Back to [{doc_title}]({parent_rel})\n"
        part_content = header + body + footer
        files_out[part_rel] = part_content
        register_anchors(part_content, part_rel, anchor_map)
        index_links.append(f"- [Part {idx:02d}: {c_title}]({posixpath.basename(stem_dir)}/{part_name})")

    preamble_body = blocks_text(preamble).strip("\n")
    # Ensure preamble retains H1 if missing
    if not preamble_body.startswith("# "):
        preamble_body = f"# {doc_title}\n\n" + preamble_body
    index_content = (
        preamble_body
        + "\n\n---\n\n## Split Sections\n\n"
        + "\n".join(index_links)
        + "\n"
    )
    files_out[rel_posix] = index_content
    register_anchors(index_content, rel_posix, anchor_map)
    return files_out, anchor_map


def extract_title_and_description(rel_posix: str, text: str, used_descs: Set[str]) -> Tuple[str, str]:
    title = posixpath.splitext(posixpath.basename(rel_posix))[0].replace("_", " ")
    paragraphs: List[str] = []
    cur: List[str] = []
    fence_char: Optional[str] = None
    fence_len = 0

    for line in text.split("\n"):
        fm = FENCE_RE.match(line)
        if fm:
            marker = fm.group(2)
            if fence_char is None:
                fence_char, fence_len = marker[0], len(marker)
            elif marker[0] == fence_char and len(marker) >= fence_len and line.strip() == marker:
                fence_char, fence_len = None, 0
            if cur:
                paragraphs.append(" ".join(cur))
                cur = []
            continue
        if fence_char is not None:
            continue
        s = line.strip()
        if s.startswith("# "):
            title = s[2:].strip()
            continue
        if not s or s.startswith("#") or s.startswith("|") or s.startswith("![") or s.startswith("!!!") or s.startswith(">") or s.startswith("<") or s.startswith("$$") or s == "---":
            if cur:
                paragraphs.append(" ".join(cur))
                cur = []
            continue
        if s.startswith("- ") or s.startswith("* "):
            s = s[2:].strip()
        cur.append(s)
    if cur:
        paragraphs.append(" ".join(cur))

    candidate = ""
    for para in paragraphs:
        plain = re.sub(r"\[([^\]]+)\]\([^)]+\)", r"\1", para)
        plain = re.sub(r"[`*_~]", "", plain)
        plain = re.sub(r"\s+", " ", plain).strip()
        if len(plain) >= 35:
            candidate = plain
            break

    if not candidate:
        candidate = f"Technical documentation and specifications for {title} in StockAnalyzer OSS."

    if len(candidate) < 70:
        candidate = f"{candidate.rstrip('.')} — StockAnalyzer OSS documentation ({title})."

    if len(candidate) > 158:
        candidate = candidate[:155].rsplit(" ", 1)[0].rstrip(",.;:") + "..."

    base_desc = candidate
    if candidate in used_descs:
        prefix = f"{title}: "
        candidate = (prefix + base_desc)[:158]
        if len(candidate) == 158:
            candidate = candidate.rsplit(" ", 1)[0].rstrip(",.;:") + "..."
    if candidate in used_descs:
        prefix = f"[{rel_posix}] "
        candidate = (prefix + base_desc)[:158]
    used_descs.add(candidate)
    return title, candidate


def inject_frontmatter(rel_posix: str, text: str, used_descs: Set[str]) -> str:
    if text.startswith("---\n"):
        return text
    title, desc = extract_title_and_description(rel_posix, text, used_descs)
    if rel_posix == "index.md":
        schema_type = "SoftwareApplication"
    elif rel_posix in {"docs/add-ticker-and-sync.md", "docs/DRAWING_TOOLS_GUIDE.md", "docs/TRAINING_AND_REINFORCEMENT_LEARNING_GUIDE.md"}:
        schema_type = "BlogPosting"
    else:
        schema_type = "TechArticle"

    fm = f"---\ndescription: {json.dumps(desc)}\nschema_type: {schema_type}\n---\n\n"
    return fm + text


def rewrite_links_and_validate(
    staged_md: Dict[str, str],
    staged_assets: Set[str],
    split_anchors: Dict[str, Dict[str, str]],
    split_origin: Dict[str, str],
) -> Tuple[Dict[str, str], List[str]]:
    all_md_keys = set(staged_md.keys())
    broken: List[str] = []
    updated: Dict[str, str] = {}

    for src_rel, content in staged_md.items():
        src_dir = posixpath.dirname(src_rel)
        resolve_base_dir = posixpath.dirname(split_origin.get(src_rel, src_rel))
        out_lines: List[str] = []
        fence_char: Optional[str] = None
        fence_len = 0

        for line in content.split("\n"):
            fm = FENCE_RE.match(line)
            if fm:
                marker = fm.group(2)
                if fence_char is None:
                    fence_char, fence_len = marker[0], len(marker)
                elif marker[0] == fence_char and len(marker) >= fence_len and line.strip() == marker:
                    fence_char, fence_len = None, 0
                out_lines.append(line)
                continue
            if fence_char is not None:
                out_lines.append(line)
                continue

            def _replace(m: re.Match) -> str:
                bang, label, raw_target = m.group(1), m.group(2), m.group(3)
                target_only = raw_target.split()[0]
                if target_only.startswith(("http://", "https://", "mailto:")):
                    # Convert internal GitHub blob/main/*.md links into relative site links if present
                    gh_prefix = "https://github.com/akuro17/StockAnalyzer-OSS/blob/main/"
                    if target_only.startswith(gh_prefix) and not bang:
                        rel_part = target_only[len(gh_prefix):]
                        path_no_frag, *frag = rel_part.split("#", 1)
                        if path_no_frag in all_md_keys:
                            rel_href = posixpath.relpath(path_no_frag, start=src_dir or ".")
                            if frag:
                                rel_href = f"{rel_href}#{frag[0]}"
                            return f"[{label}]({rel_href})"
                    return m.group(0)

                if target_only.startswith("#"):
                    frag = target_only[1:]
                    # If src_rel itself was an index of a split file, redirect intra-doc #anchor to chunk
                    if src_rel in split_anchors and frag in split_anchors[src_rel]:
                        target_chunk = split_anchors[src_rel][frag]
                        if target_chunk != src_rel:
                            rel_href = posixpath.relpath(target_chunk, start=src_dir or ".")
                            return f"[{label}]({rel_href}#{frag})"
                    # GitHub GFM turns " & " into "--" while Python-Markdown collapses "--" -> "-"
                    if "--" in frag:
                        collapsed = re.sub(r"-{2,}", "-", frag)
                        return f"[{label}](#{collapsed})"
                    return m.group(0)

                path_part, *frag = target_only.split("#", 1)
                resolved_src = posixpath.normpath(posixpath.join(src_dir, path_part) if src_dir else path_part)
                resolved_orig = posixpath.normpath(posixpath.join(resolve_base_dir, path_part) if resolve_base_dir else path_part)
                if resolved_src in all_md_keys or resolved_src in staged_assets or resolved_src == "README.md":
                    resolved = resolved_src
                elif resolved_orig.startswith("..") and not resolved_src.startswith(".."):
                    # Split-part depth (docs/<stem>/part_NN.md) can still reach the repo root
                    # for links authored relative to docs/ja/ (e.g. ../../Source.cs).
                    resolved = resolved_src
                else:
                    resolved = resolved_orig
                if resolved == "README.md":
                    resolved = "index.md"

                if bang or posixpath.splitext(resolved)[1].lower() in IMAGE_EXTENSIONS:
                    if resolved not in staged_assets:
                        broken.append(f"{src_rel}: missing asset '{resolved}'")
                    elif resolved != path_part and not resolved.startswith(".."):
                        rel_asset = posixpath.relpath(resolved, start=src_dir or ".")
                        return f"{bang}[{label}]({rel_asset})"
                    return m.group(0)

                if path_part.endswith(".md"):
                    if resolved in split_anchors and frag:
                        anchor = frag[0]
                        if anchor in split_anchors[resolved]:
                            resolved = split_anchors[resolved][anchor]
                    if resolved not in all_md_keys:
                        broken.append(f"{src_rel}: broken link '{path_part}' -> '{resolved}'")
                        return m.group(0)
                    rel_href = posixpath.relpath(resolved, start=src_dir or ".")
                    if frag:
                        rel_href = f"{rel_href}#{frag[0]}"
                    return f"[{label}]({rel_href})"

                # Non-markdown repo files (e.g., appsettings.example.json) -> link to GitHub blob
                if not resolved.startswith(".."):
                    return f"[{label}](https://github.com/akuro17/StockAnalyzer-OSS/blob/main/{resolved})"
                return m.group(0)

            out_lines.append(LINK_RE.sub(_replace, line))

        updated[src_rel] = "\n".join(out_lines)

    return updated, broken


def stage_docs(source_dir: Path, output_dir: Path, dev_layout: bool) -> None:
    if output_dir.exists():
        shutil.rmtree(output_dir)
    output_dir.mkdir(parents=True, exist_ok=True)

    raw_md: Dict[str, str] = {}
    staged_assets: Set[str] = set()

    def read_utf8(path: Path) -> str:
        return path.read_text(encoding="utf-8-sig").replace("\r\n", "\n")

    # Root files
    for root_name, dest_name in [
        ("README.md", "index.md"),
        ("CHANGELOG.md", "CHANGELOG.md"),
        ("CONTRIBUTING.md", "CONTRIBUTING.md"),
        ("SECURITY.md", "SECURITY.md"),
        ("THIRD_PARTY_NOTICES.md", "THIRD_PARTY_NOTICES.md"),
    ]:
        p = source_dir / root_name
        if p.is_file():
            txt = read_utf8(p)
            if dev_layout:
                txt = convert_oss_doc_text(txt, root_name)
            raw_md[dest_name] = txt

    # docs/**
    docs_root = source_dir / "docs"
    if dev_layout:
        # Map dev repo docs exactly like prepare_oss_files.ps1
        explicit_files = [
            (docs_root / "DRAWING_TOOLS_GUIDE.md", "docs/DRAWING_TOOLS_GUIDE.md"),
            (docs_root / "MCP_SERVER_COMMAND_REFERENCE.md", "docs/MCP_SERVER_COMMAND_REFERENCE.md"),
            (docs_root / "TRAINING_AND_REINFORCEMENT_LEARNING_GUIDE.md", "docs/TRAINING_AND_REINFORCEMENT_LEARNING_GUIDE.md"),
            (docs_root / "indicators_formulas.md", "docs/indicators_formulas.md"),
            (docs_root / "ja" / "API_SPECIFICATION.md", "docs/API_SPECIFICATION.md"),
            (docs_root / "SKILL" / "formula_code_reference_policy.md", "docs/formula_code_reference_policy.md"),
        ]
        for src_p, dest_rel in explicit_files:
            if src_p.is_file():
                raw_md[dest_rel] = convert_oss_doc_text(read_utf8(src_p), dest_rel)

        folder_maps = [
            (docs_root / "OSS", "docs/ReferenceManual"),
            (docs_root / "MCP", "docs/MCP"),
            (docs_root / "Github", "docs"),
        ]
        for folder_path, prefix in folder_maps:
            if not folder_path.is_dir():
                continue
            for item in sorted(folder_path.rglob("*")):
                if not item.is_file():
                    continue
                rel_sub = item.relative_to(folder_path).as_posix()
                dest_rel = f"{prefix}/{rel_sub}"
                if item.suffix.lower() == ".md":
                    raw_md[dest_rel] = convert_oss_doc_text(read_utf8(item), dest_rel)
                else:
                    dest_file = output_dir / dest_rel
                    dest_file.parent.mkdir(parents=True, exist_ok=True)
                    shutil.copy2(item, dest_file)
                    staged_assets.add(dest_rel)
    else:
        for item in sorted(docs_root.rglob("*")):
            if not item.is_file():
                continue
            dest_rel = f"docs/{item.relative_to(docs_root).as_posix()}"
            if item.suffix.lower() == ".md":
                raw_md[dest_rel] = read_utf8(item)
            else:
                dest_file = output_dir / dest_rel
                dest_file.parent.mkdir(parents=True, exist_ok=True)
                shutil.copy2(item, dest_file)
                staged_assets.add(dest_rel)

    # Copy katex-init.js if present in .github/pages_overrides/assets/
    katex_js = source_dir / ".github" / "pages_overrides" / "assets" / "katex-init.js"
    if katex_js.is_file():
        assets_dir = output_dir / "assets"
        assets_dir.mkdir(parents=True, exist_ok=True)
        shutil.copy2(katex_js, assets_dir / "katex-init.js")

    # Convert alerts and split oversized docs (> MAX_CHUNK_BYTES)
    staged_md: Dict[str, str] = {}
    split_anchors: Dict[str, Dict[str, str]] = {}
    split_origin: Dict[str, str] = {}

    for rel_posix, raw_text in sorted(raw_md.items()):
        converted = convert_gfm_alerts(raw_text)
        byte_len = len(converted.encode("utf-8"))
        if byte_len > MAX_CHUNK_BYTES:
            chunks, anchor_map = split_large_markdown(rel_posix, converted)
            split_anchors[rel_posix] = anchor_map
            for chunk_rel, chunk_text in chunks.items():
                staged_md[chunk_rel] = chunk_text
                split_origin[chunk_rel] = rel_posix
        else:
            staged_md[rel_posix] = converted

    # Redirect intra-doc anchors for split chunks
    for chunk_rel, orig_rel in split_origin.items():
        if orig_rel in split_anchors and chunk_rel != orig_rel:
            split_anchors[chunk_rel] = split_anchors[orig_rel]

    # Rewrite relative links and validate 0 broken links
    rewritten_md, broken = rewrite_links_and_validate(staged_md, staged_assets, split_anchors, split_origin)
    if broken:
        raise RuntimeError("Staging link validation failed:\n" + "\n".join(broken[:50]))

    # Inject unique SEO frontmatter & write files
    used_descs: Set[str] = set()
    for rel_posix, content in sorted(rewritten_md.items()):
        final_text = inject_frontmatter(rel_posix, content, used_descs)
        out_path = output_dir / rel_posix
        out_path.parent.mkdir(parents=True, exist_ok=True)
        out_path.write_text(final_text, encoding="utf-8", newline="\n")

    print(f"Staged {len(rewritten_md)} Markdown pages and {len(staged_assets)} assets into {output_dir}")


def _write_text_atomic(path: Path, content: str) -> None:
    tmp_path = path.with_name(f".{path.name}.tmp")
    tmp_path.write_text(content, encoding="utf-8", newline="\n")
    os.replace(tmp_path, path)


def postprocess_site(site_dir: Path) -> None:
    sitemap = site_dir / "sitemap.xml"
    if not sitemap.is_file() or sitemap.stat().st_size == 0:
        raise RuntimeError(f"Missing or empty sitemap.xml in {site_dir}")

    _write_text_atomic(
        site_dir / "robots.txt",
        "User-agent: *\nAllow: /\n\nSitemap: https://akuro17.github.io/sitemap.xml\n",
    )

    _write_text_atomic(
        site_dir / "llms.txt",
        "# StockAnalyzer OSS\n"
        "\n"
        "> Cross-platform stock analysis, technical charting, backtesting, and read-only-by-default MCP server (.NET 8 & Python).\n"
        "\n"
        "## AI Agent Entry Points (Read First)\n"
        "- [AI Agent Playbook](https://akuro17.github.io/docs/AI_AGENT/): 6-phase autonomous execution model, preflight checklist, opt-in CLI flag matrix, and exit codes.\n"
        "- [MCP vs. GUI Routing Matrix](https://akuro17.github.io/docs/AI_AGENT/routing-matrix/): deterministic routing table (`MCP_DEFAULT`, `MCP_OPT_IN`, `CLI_HEADLESS`, `GUI_REQUIRED`, `UNSUPPORTED_OR_BLOCKED`).\n"
        "- [GUI Automation Reference](https://akuro17.github.io/docs/AI_AGENT/gui-automation/): verified AutomationIds, async completion signals, and error recovery for MCP-unreachable workflows.\n"
        "\n"
        "## Safety Boundary\n"
        "- `StockAnalyzer.McpServer` is read-only and zero-mutation by default (`zero_mutation`, `no_external_effects`).\n"
        "- Opt-in flags scope writes/execution strictly: `--enable-notes-write`, `--enable-portfolio-write`, `--enable-chart-export`, `--enable-execution` (OS temp sandbox only), `--enable-discussion` (in-memory only).\n"
        "- `sa_invoke_action` under `--progressive-discovery` dispatches opt-in MCP tools only; it never controls GUI windows, settings, ticker sync, or production model registration.\n"
        "\n"
        "## MCP Specifications\n"
        "- [MCP Server Command Reference](https://akuro17.github.io/docs/MCP_SERVER_COMMAND_REFERENCE/)\n"
        "- [MCP Tool Reference Index](https://akuro17.github.io/docs/MCP/)\n"
        "\n"
        "## Technical References\n"
        "- [API Specification](https://akuro17.github.io/docs/API_SPECIFICATION/)\n"
        "- [Indicator Formulas](https://akuro17.github.io/docs/indicators_formulas/)\n"
        "- [Training & Reinforcement Learning Guide](https://akuro17.github.io/docs/TRAINING_AND_REINFORCEMENT_LEARNING_GUIDE/)\n",
    )

    # Ensure GitHub Pages does not treat generated site as a Jekyll project
    (site_dir / ".nojekyll").write_text("", encoding="utf-8")

    img_re = re.compile(r"<img\b([^>]*)>", re.IGNORECASE)
    canonical_re = re.compile(r'<link\s+rel=["\']canonical["\']\s+href=["\']([^"\']+)["\']', re.IGNORECASE)
    meta_desc_re = re.compile(r'<meta\s+name=["\']description["\']\s+content=["\']([^"\']*)["\']', re.IGNORECASE)
    jsonld_re = re.compile(r'<script\s+type=["\']application/ld\+json["\']>(.*?)</script>', re.DOTALL | re.IGNORECASE)

    html_files = sorted(site_dir.rglob("*.html"))
    seen_descriptions: Dict[str, str] = {}
    errors: List[str] = []

    for html_file in html_files:
        rel = html_file.relative_to(site_dir).as_posix()
        raw = html_file.read_text(encoding="utf-8")

        # Inject loading="lazy" on <img> tags lacking loading=
        def _add_lazy(m: re.Match) -> str:
            attrs = m.group(1)
            if re.search(r"\bloading\s*=", attrs, re.IGNORECASE):
                return m.group(0)
            stripped = attrs.rstrip()
            if stripped.endswith("/"):
                return f'<img{stripped[:-1].rstrip()} loading="lazy" />'
            return f'<img{stripped} loading="lazy">'

        updated = img_re.sub(_add_lazy, raw)
        if updated != raw:
            html_file.write_text(updated, encoding="utf-8", newline="\n")

        # Skip search/404 and Search Console verification files for SEO metadata uniqueness gate
        if rel in {"404.html", "search.html"} or rel.startswith("search/") or re.fullmatch(r"google[0-9a-f]+\.html", rel):
            continue

        cm = canonical_re.search(updated)
        if not cm or not cm.group(1).startswith("https://akuro17.github.io/") or "/StockAnalyzer-OSS/" in cm.group(1):
            errors.append(f"{rel}: missing or invalid canonical URL")

        dm = meta_desc_re.search(updated)
        if not dm or not dm.group(1).strip():
            errors.append(f"{rel}: missing meta description")
        else:
            desc_val = html.unescape(dm.group(1).strip())
            if desc_val in seen_descriptions:
                errors.append(f"{rel}: duplicate meta description with {seen_descriptions[desc_val]}")
            else:
                seen_descriptions[desc_val] = rel

        scripts = jsonld_re.findall(updated)
        if not scripts:
            errors.append(f"{rel}: missing JSON-LD script")
        for idx, block in enumerate(scripts):
            if re.search(r"\{\{[^}]*\}\}", block):
                errors.append(f"{rel}: unresolved template placeholder in JSON-LD #{idx}")
            try:
                json.loads(block)
            except json.JSONDecodeError as exc:
                errors.append(f"{rel}: invalid JSON-LD #{idx}: {exc}")

        # SEC004_IDENTITY guard on built HTML
        for line_no, line in enumerate(updated.splitlines(), start=1):
            stripped = AUTH_HANDLE_RE.sub("", line)
            if HANDLE_PREFIX_RE.search(stripped):
                errors.append(f"{rel}:{line_no}: SEC004_IDENTITY risk (unauthorized handle outside 'akuro17')")
                break

    if errors:
        raise RuntimeError("Post-build HTML validation failed:\n" + "\n".join(errors[:40]))

    print(f"Post-processed and validated {len(html_files)} HTML pages (unique meta descriptions: {len(seen_descriptions)}, sitemap.xml OK).")


def main() -> int:
    parser = argparse.ArgumentParser(description="Build and validate StockAnalyzer-OSS MkDocs pages.")
    sub = parser.add_subparsers(dest="command", required=True)

    p_stage = sub.add_parser("stage", help="Stage Markdown and assets into MkDocs docs_dir.")
    p_stage.add_argument("--source-dir", type=Path, default=Path("."))
    p_stage.add_argument("--output-dir", type=Path, default=Path("site_docs"))
    p_stage.add_argument("--dev-layout", action="store_true", help="Map private dev docs layout (docs/OSS, docs/Github, docs/ja) to OSS layout.")

    p_post = sub.add_parser("postprocess", help="Add lazy loading and validate built HTML and sitemap.xml.")
    p_post.add_argument("--site-dir", type=Path, default=Path("site"))

    args = parser.parse_args()
    if args.command == "stage":
        stage_docs(args.source_dir.resolve(), args.output_dir.resolve(), args.dev_layout)
    elif args.command == "postprocess":
        postprocess_site(args.site_dir.resolve())
    return 0


if __name__ == "__main__":
    sys.exit(main())
