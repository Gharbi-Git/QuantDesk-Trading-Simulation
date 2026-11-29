import { loader } from '@monaco-editor/react'
import { ThemedMonacoEditor as Editor } from '../settings/ThemedMonacoEditor'
import * as monaco from "monaco-editor";
import EditorWorker from "monaco-editor/editor/editor.worker.js?worker";
import type { OnMount } from "@monaco-editor/react";

self.MonacoEnvironment = {
  getWorker() {
    return new EditorWorker();
  },
};

loader.config({ monaco });

type PythonEditorProps = {
  fileId: string;
  filename: string;
  value: string;
  onChange: (value: string) => void;
  onMount?: OnMount;
};

export function PythonEditor({
  fileId,
  filename,
  value,
  onChange,
  onMount,
}: PythonEditorProps) {
  const language = filename.endsWith(".py")
    ? "python"
    : filename.endsWith(".md")
      ? "markdown"
      : "plaintext";

  return (
    <Editor
      height="100%"
      width="100%"
      path={`file:///research/${fileId}`}
      language={language}
      value={value}
      theme="quantdesk-research"
      onChange={(value) => onChange(value ?? "")}
      onMount={onMount}
      saveViewState={false}
      keepCurrentModel={true}
      beforeMount={(monaco) => {
        monaco.editor.defineTheme("quantdesk-research", {
          base: "vs-dark",
          inherit: true,
          rules: [],
          colors: {
            "editor.background": "#191b1e",
            "editor.foreground": "#d4d7dd",
            "editorLineNumber.foreground": "#626872",
            "editorLineNumber.activeForeground": "#c8cdd5",
            "editorCursor.foreground": "#a6c4e8",
            "editor.lineHighlightBackground": "#ffffff07",
            "editor.selectionBackground": "#365778",
            "editorIndentGuide.background1": "#30343a",
            "editorIndentGuide.activeBackground1": "#505862",
            "editorWidget.background": "#24272b",
            "editorWidget.border": "#3b4149",
          },
        });
      }}
      options={{
        fontFamily: "'Cascadia Code', Consolas, monospace",
        fontSize: 14,
        lineHeight: 23,
        fontLigatures: true,
        automaticLayout: true,
        editContext: false,
        experimentalGpuAcceleration: "off",
        minimap: { enabled: false },
        scrollBeyondLastLine: false,
        smoothScrolling: true,
        cursorSmoothCaretAnimation: "on",
        cursorBlinking: "smooth",
        renderLineHighlight: "line",
        tabSize: 4,
        insertSpaces: true,
        wordWrap: "off",
        folding: true,
        bracketPairColorization: {
          enabled: true,
        },
        padding: {
          top: 14,
          bottom: 14,
        },
        scrollbar: {
          verticalScrollbarSize: 10,
          horizontalScrollbarSize: 10,
        },
      }}
    />
  );
}
