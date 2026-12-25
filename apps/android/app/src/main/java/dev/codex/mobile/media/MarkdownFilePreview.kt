package dev.codex.mobile

import androidx.compose.foundation.clickable
import androidx.compose.foundation.ScrollState
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

private data class MarkdownFileRead(val document: MarkdownFileDocument?)
private data class MarkdownFileFormat(val rendering: MarkdownFileRendering?)

@Composable internal fun MarkdownFilePreview(body: MessageMediaBody, modifier: Modifier = Modifier) {
    val execution = LocalMobileExecution.current
    var fullSourceRequested by remember(body) { mutableStateOf(false) }
    val result by produceState<MarkdownFileRead?>(null, body, execution) {
        value = withContext(execution.computation) { MarkdownFileRead(markdownFileDocument(body.bytes)) }
    }
    val fullSource by produceState<MarkdownFileRead?>(null, body, fullSourceRequested, execution) {
        if (fullSourceRequested) value = withContext(execution.computation) {
            MarkdownFileRead(markdownFileDocument(body.bytes, fullSource = true))
        }
    }
    val read = result
    val document = read?.document
    when {
        read == null -> Box(modifier, contentAlignment = Alignment.Center) {
            CircularProgressIndicator(Modifier.size(32.dp))
        }
        document == null -> Box(modifier, contentAlignment = Alignment.Center) {
            Text(stringResource(R.string.ui_file_open_note), style = MaterialTheme.typography.bodyMedium)
        }
        else -> MarkdownFileReader(document, fullSource, fullSourceRequested && fullSource == null,
            { fullSourceRequested = true }, modifier)
    }
}

private data class MarkdownFileSearchResult(
    val query: String,
    val sourceMode: Boolean,
    val document: MarkdownFileDocument,
    val search: MarkdownFileSearch,
)

@Composable private fun MarkdownFileReader(
    document: MarkdownFileDocument,
    fullSource: MarkdownFileRead?,
    readingFullSource: Boolean,
    readFullSource: () -> Unit,
    modifier: Modifier,
) {
    var formatRequested by remember(document) { mutableStateOf(document.formatOnOpen) }
    var formattedSelected by remember(document) { mutableStateOf(document.formatOnOpen) }
    var searchOpen by remember { mutableStateOf(false) }
    var query by remember { mutableStateOf("") }
    var matchIndex by remember { mutableIntStateOf(0) }
    var outlineOpen by remember { mutableStateOf(false) }
    var copied by remember { mutableStateOf(false) }
    val scope = rememberCoroutineScope()
    val clipboard = LocalClipboardManager.current
    val execution = LocalMobileExecution.current
    val format by produceState<MarkdownFileFormat?>(null, document, formatRequested, execution) {
        if (formatRequested) value = withContext(execution.computation) { MarkdownFileFormat(document.render()) }
    }
    val rendering = format?.rendering
    val formatting = formatRequested && format == null
    val sourceMode = rendering == null || !formattedSelected
    val selectedRendering = rendering.takeUnless { sourceMode }
    val sourceDocument = fullSource?.document ?: document
    val visibleDocument = if (sourceMode) sourceDocument else document
    val renderedPosition = rememberLazyListState()
    val sourcePosition = rememberLazyListState()
    val tablePositions = remember(document) { mutableMapOf<Int, ScrollState>() }
    val position = if (sourceMode) sourcePosition else renderedPosition
    val result by produceState<MarkdownFileSearchResult?>(null, visibleDocument, selectedRendering, sourceMode, query, execution) {
        value = if (query.isBlank()) null else withContext(execution.computation) {
            val search = if (sourceMode) MarkdownFileSearch.source(visibleDocument, query)
            else MarkdownFileSearch.rendered(requireNotNull(selectedRendering), query)
            MarkdownFileSearchResult(query, sourceMode, visibleDocument, search)
        }
    }
    LaunchedEffect(sourceMode, visibleDocument) { matchIndex = 0 }
    val currentSearch = result?.takeIf { it.query == query && it.sourceMode == sourceMode && it.document === visibleDocument }?.search
    val matchCount = currentSearch?.matchCount ?: 0
    LaunchedEffect(currentSearch, matchIndex, position) {
        val row = currentSearch?.rowAt(matchIndex) ?: return@LaunchedEffect
        if (position.layoutInfo.visibleItemsInfo.none { it.index == row }) position.scrollToItem(row)
    }

    Column(modifier, verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            if (format == null || rendering != null) {
                SingleChoiceSegmentedButtonRow(Modifier.weight(1f)) {
                    SegmentedButton(
                        selected = !sourceMode,
                        onClick = {
                            if (sourceMode) {
                                formatRequested = true
                                formattedSelected = true
                                matchIndex = 0
                            }
                        },
                        enabled = !formatting || !formattedSelected,
                        shape = SegmentedButtonDefaults.itemShape(0, 2),
                        icon = {},
                        modifier = Modifier.testTag("markdown-file-preview-mode"),
                    ) { Text(stringResource(R.string.markdown_file_preview), maxLines = 1) }
                    SegmentedButton(
                        selected = sourceMode,
                        onClick = {
                            if (formattedSelected) {
                                formattedSelected = false
                                matchIndex = 0
                            }
                        },
                        shape = SegmentedButtonDefaults.itemShape(1, 2),
                        icon = {},
                        modifier = Modifier.testTag("markdown-file-source-mode"),
                    ) { Text(stringResource(R.string.markdown_file_source), maxLines = 1) }
                }
            } else {
                Text(stringResource(R.string.markdown_file_source_only), Modifier.weight(1f), style = MaterialTheme.typography.bodySmall)
            }
            if (!sourceMode && rendering?.headings?.isNotEmpty() == true) {
                IconButton(onClick = { outlineOpen = true }, modifier = Modifier.testTag("markdown-file-outline")) {
                    ChatIcon(ChatGlyph.Menu, stringResource(R.string.markdown_file_outline))
                }
            }
            if (sourceDocument.canCopySource) {
                IconButton(onClick = {
                    clipboard.setText(AnnotatedString(sourceDocument.source))
                    copied = true
                }, modifier = Modifier.testTag("markdown-file-copy")) {
                    ChatIcon(
                        if (copied) ChatGlyph.Check else ChatGlyph.Copy,
                        stringResource(if (copied) R.string.ui_copied else R.string.markdown_file_copy),
                    )
                }
            }
            IconButton(onClick = {
                searchOpen = !searchOpen
                if (!searchOpen) { query = ""; matchIndex = 0 }
            }, modifier = Modifier.testTag("markdown-file-search")) {
                ChatIcon(
                    if (searchOpen) ChatGlyph.Close else ChatGlyph.Search,
                    stringResource(if (searchOpen) R.string.markdown_file_close_search else R.string.markdown_file_search),
                )
            }
        }
        if (formatting) {
            Text(stringResource(R.string.markdown_file_formatting), style = MaterialTheme.typography.bodySmall)
            LinearProgressIndicator(Modifier.fillMaxWidth().testTag("markdown-file-formatting"))
        } else if (!formatRequested) {
            Text(stringResource(R.string.markdown_file_format_on_request), style = MaterialTheme.typography.bodySmall)
        }
        if (visibleDocument.truncated) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(stringResource(R.string.file_preview_truncated), Modifier.weight(1f).testTag("file-preview-truncated"),
                    style = MaterialTheme.typography.bodySmall)
                if (fullSource == null || fullSource.document != null) {
                    TextButton(onClick = {
                        formattedSelected = false
                        readFullSource()
                    }, enabled = !readingFullSource, modifier = Modifier.testTag("markdown-file-full-source")) {
                        Text(stringResource(R.string.markdown_file_full_source))
                    }
                }
            }
            if (readingFullSource) LinearProgressIndicator(Modifier.fillMaxWidth())
            if (fullSource != null && fullSource.document == null) {
                Text(stringResource(R.string.ui_file_open_note), style = MaterialTheme.typography.bodySmall)
            }
        }
        if (searchOpen) MarkdownFileFindBar(query, matchCount, matchIndex,
            onQuery = { query = it; matchIndex = 0 },
            onStep = { direction -> if (matchCount > 0) matchIndex = (matchIndex + direction + matchCount) % matchCount },
        )
        val codeBackground = MaterialTheme.colorScheme.surfaceContainerHigh
        val linkColor = LocalContentColor.current
        val sourceStyle = MaterialTheme.typography.bodyMedium.copy(fontFamily = FontFamily.Monospace)
        LazyColumn(
            state = position,
            contentPadding = PaddingValues(bottom = 8.dp),
            verticalArrangement = Arrangement.spacedBy(if (sourceMode) 0.dp else 16.dp),
            modifier = Modifier.fillMaxWidth().weight(1f).testTag("markdown-file-body"),
        ) {
            items(if (sourceMode) sourceDocument.sourceRows.size else rendering?.blocks.orEmpty().size) { index ->
                val selection = currentSearch?.matches(index, matchIndex)
                if (sourceMode) {
                    SelectionContainer {
                        MarkdownText(AnnotatedString(sourceDocument.sourceRows[index].text), sourceStyle, selection?.matches(0), Modifier.fillMaxWidth())
                    }
                } else {
                    val block = requireNotNull(rendering).blocks[index]
                    val tableScroll = (block as? MarkdownBlock.Table)?.scrollGroup?.let { group ->
                        tablePositions.getOrPut(group) { ScrollState(0) }
                    }
                    SelectionContainer {
                        MarkdownBlockContent(block, { inlineMarkdown(it, codeBackground, linkColor) }, search = selection, tableScroll = tableScroll)
                    }
                }
            }
        }
    }
    if (outlineOpen && rendering != null) AlertDialog(
        onDismissRequest = { outlineOpen = false },
        title = { Text(stringResource(R.string.markdown_file_outline)) },
        text = {
            LazyColumn(Modifier.fillMaxWidth().heightIn(max = 360.dp)) {
                items(rendering.headings.size) { index ->
                    val heading = rendering.headings[index]
                    Text(
                        heading.text,
                        Modifier.fillMaxWidth()
                            .testTag("markdown-file-heading-${heading.row}")
                            .clickable {
                                outlineOpen = false
                                scope.launch { renderedPosition.scrollToItem(heading.row) }
                            }
                            .heightIn(min = 48.dp)
                            .padding(start = (heading.level - 1).coerceAtMost(4).times(12).dp, top = 12.dp, bottom = 12.dp),
                    )
                }
            }
        },
        confirmButton = { TextButton(onClick = { outlineOpen = false }) { Text(stringResource(R.string.markdown_file_close)) } },
    )
}

@Composable private fun MarkdownFileFindBar(
    query: String,
    count: Int,
    index: Int,
    onQuery: (String) -> Unit,
    onStep: (Int) -> Unit,
) {
    val focus = remember { FocusRequester() }
    val keyboard = LocalSoftwareKeyboardController.current
    LaunchedEffect(Unit) { focus.requestFocus(); keyboard?.show() }
    Row(verticalAlignment = Alignment.CenterVertically) {
        OutlinedTextField(
            value = query,
            onValueChange = onQuery,
            placeholder = { Text(stringResource(R.string.markdown_file_search), maxLines = 1) },
            singleLine = true,
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
            keyboardActions = KeyboardActions(onSearch = { keyboard?.hide() }),
            modifier = Modifier.weight(1f).focusRequester(focus).testTag("markdown-file-query"),
        )
        if (query.isNotBlank()) Text(
            stringResource(R.string.markdown_file_match_count, if (count == 0) 0 else index + 1, count),
            Modifier.padding(start = 8.dp).testTag("markdown-file-match-count"),
            style = MaterialTheme.typography.labelMedium,
            maxLines = 1,
        )
        IconButton(onClick = { onStep(-1) }, enabled = count > 0, modifier = Modifier.testTag("markdown-file-previous")) {
            ChatIcon(ChatGlyph.ChevronDown, stringResource(R.string.markdown_file_previous), Modifier.rotate(180f))
        }
        IconButton(onClick = { onStep(1) }, enabled = count > 0, modifier = Modifier.testTag("markdown-file-next")) {
            ChatIcon(ChatGlyph.ChevronDown, stringResource(R.string.markdown_file_next))
        }
    }
}
