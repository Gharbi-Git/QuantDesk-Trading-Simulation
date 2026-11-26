import "./research-dialogs.css";

type ButtonKind = "primary" | "danger" | "secondary";

type DialogButton<T extends string> = {
  value: T;
  label: string;
  kind: ButtonKind;
};

type DialogOptions<T extends string> = {
  title: string;
  message: string;
  detail?: string;
  tone?: "warning" | "danger" | "neutral";
  buttons: readonly DialogButton<T>[];
};

let activeDialog: HTMLDialogElement | null = null;

export function hasResearchDialog(): boolean {
  return activeDialog !== null;
}

export function requestResearchDecision<T extends string>(
  options: DialogOptions<T>,
): Promise<T | "cancel"> {
  // Prevent overlapping confirmation dialogs.
  if (activeDialog) {
    return Promise.resolve("cancel");
  }

  return new Promise((resolve) => {
    const previousFocus =
      document.activeElement instanceof HTMLElement
        ? document.activeElement
        : null;

    const dialog = document.createElement("dialog");

    dialog.className = "qd-confirm-dialog";
    dialog.dataset.rsConfirm = "true";

    dialog.dataset.theme =
      document
        .querySelector(".research-studio")
        ?.getAttribute("data-research-theme") ?? "graphite";

    dialog.dataset.tone = options.tone ?? "neutral";

    const titleId = `qd-dialog-${crypto.randomUUID()}`;
    const messageId = `${titleId}-message`;

    dialog.setAttribute("aria-labelledby", titleId);

    dialog.setAttribute("aria-describedby", messageId);

    const shell = document.createElement("div");

    shell.className = "qd-confirm-shell";

    const header = document.createElement("header");

    header.className = "qd-confirm-header";

    const icon = document.createElement("span");

    icon.className = "qd-confirm-symbol";
    icon.setAttribute("aria-hidden", "true");

    icon.textContent =
      options.tone === "danger" || options.tone === "warning" ? "!" : "i";

    const heading = document.createElement("h2");

    heading.id = titleId;
    heading.textContent = options.title;

    header.append(icon, heading);

    const message = document.createElement("p");

    message.id = messageId;
    message.className = "qd-confirm-message";
    message.textContent = options.message;

    shell.append(header, message);

    if (options.detail) {
      const detail = document.createElement("p");

      detail.className = "qd-confirm-detail";
      detail.textContent = options.detail;

      shell.append(detail);
    }

    const actions = document.createElement("footer");

    actions.className = "qd-confirm-actions";

    let finished = false;

    function finish(result: T | "cancel") {
      if (finished) return;

      finished = true;

      if (dialog.open) {
        dialog.close();
      }

      dialog.remove();

      if (activeDialog === dialog) {
        activeDialog = null;
      }

      if (previousFocus?.isConnected) {
        previousFocus.focus({
          preventScroll: true,
        });
      }

      resolve(result);
    }

    function createButton(
      label: string,
      kind: ButtonKind,
      callback: () => void,
    ) {
      const button = document.createElement("button");

      button.type = "button";

      button.className = `qd-confirm-button qd-confirm-${kind}`;

      button.textContent = label;

      button.addEventListener("click", callback);

      return button;
    }

    const cancelButton = createButton("Cancel", "secondary", () =>
      finish("cancel"),
    );

    actions.append(cancelButton);

    for (const item of options.buttons) {
      actions.append(
        createButton(item.label, item.kind, () => finish(item.value)),
      );
    }

    shell.append(actions);
    dialog.append(shell);

    dialog.addEventListener("cancel", (event) => {
      event.preventDefault();
      event.stopPropagation();

      finish("cancel");
    });

    dialog.addEventListener("close", () => finish("cancel"));

    dialog.addEventListener("click", (event) => {
      event.stopPropagation();

      if (event.target === dialog) {
        finish("cancel");
      }
    });

    dialog.addEventListener("keydown", (event) => {
      event.stopPropagation();
    });

    activeDialog = dialog;

    const openDialogs = Array.from(
      document.querySelectorAll<HTMLDialogElement>("dialog[open]"),
    );

    const parentDialog = openDialogs[openDialogs.length - 1];

    const host = parentDialog ?? document.body;

    host.appendChild(dialog);

    try {
      dialog.showModal();

      cancelButton.focus();
    } catch (error) {
      console.error("[QuantDesk] Confirmation dialog failed:", error);

      finish("cancel");
    }
  });
}

type ConfirmationOptions = {
  title: string;
  message: string;
  detail?: string;
  confirmLabel: string;
  destructive?: boolean;
};

export async function confirmResearchAction(
  options: ConfirmationOptions,
): Promise<boolean> {
  const result = await requestResearchDecision({
    title: options.title,
    message: options.message,
    detail: options.detail,

    tone: options.destructive ? "danger" : "warning",

    buttons: [
      {
        value: "confirm",
        label: options.confirmLabel,

        kind: options.destructive ? "danger" : "primary",
      },
    ],
  });

  return result === "confirm";
}
