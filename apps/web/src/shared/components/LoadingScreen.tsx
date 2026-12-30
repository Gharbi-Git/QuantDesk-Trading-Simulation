import './loading-screen.css'

type Props = {
  message?: string
  fullScreen?: boolean
}

export function LoadingScreen({
  message = 'Loading QuantDesk...',
  fullScreen = true,
}: Props) {
  return (
    <section
      className={[
        'qd-loading-screen',
        fullScreen
          ? 'qd-loading-fullscreen'
          : 'qd-loading-inline',
      ].join(' ')}
      role="status"
      aria-live="polite"
      aria-busy="true"
    >
      <div className="qd-loading-content">
        <svg
          className="qd-loading-logo"
          viewBox="0 0 64 64"
          fill="none"
          aria-hidden="true"
        >
          <rect
            x="6"
            y="6"
            width="52"
            height="52"
            rx="10"
            stroke="currentColor"
            strokeWidth="1.5"
          />

          <path
            d="M16 43 26 30 34 36 48 19"
            stroke="currentColor"
            strokeWidth="2.5"
            strokeLinecap="round"
            strokeLinejoin="round"
          />

          <circle
            cx="48"
            cy="19"
            r="3"
            fill="currentColor"
          />
        </svg>

        <div className="qd-loading-brand">
          QUANTDESK
        </div>

        <div className="qd-loading-subtitle">
          QUANTITATIVE RESEARCH PLATFORM
        </div>

        <div
          className="qd-loading-track"
          aria-hidden="true"
        >
          <div className="qd-loading-progress" />
        </div>

        <div className="qd-loading-message">
          {message}
        </div>
      </div>
    </section>
  )
}
