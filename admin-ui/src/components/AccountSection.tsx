import { useId, useState } from 'react';
import { ApiError, api } from '../api';
import { useLiveAnnouncer } from './LiveAnnouncer';
import { FormField } from './FormField';

interface Props {
  username: string;
  /** Called on a 401: the session has ended, so the person signs in again. */
  onSessionEnded: () => void;
}

type AccountMessage =
  | { ok: true; text: string }
  | { ok: false; kind: 'mismatch' | 'submit'; text: string };

export function AccountSection({ username, onSessionEnded }: Props) {
  const { announce } = useLiveAnnouncer();
  const hintId = useId();
  const errorId = useId();
  const [current, setCurrent] = useState('');
  const [next, setNext] = useState('');
  const [repeat, setRepeat] = useState('');
  const [message, setMessage] = useState<AccountMessage | null>(null);
  const [busy, setBusy] = useState(false);

  const showMessage = (msg: AccountMessage) => {
    setMessage(msg);
    announce(msg.text, msg.ok ? 'polite' : 'assertive');
  };

  const submit = async (e: React.FormEvent) => {
    e.preventDefault();
    setMessage(null);
    if (next !== repeat) {
      showMessage({ ok: false, kind: 'mismatch', text: 'The two new passwords are not the same.' });
      return;
    }
    setBusy(true);
    try {
      await api.changePassword(current, next);
      setCurrent('');
      setNext('');
      setRepeat('');
      showMessage({ ok: true, text: 'Password changed. Any other signed-in browsers were signed out.' });
    } catch (err) {
      if (err instanceof ApiError && err.status === 401) {
        onSessionEnded();
        return;
      }
      showMessage({ ok: false, kind: 'submit', text: err instanceof Error ? err.message : 'Could not change the password.' });
    } finally {
      setBusy(false);
    }
  };

  const field = 'ui-field mt-1.5 w-full rounded-lg px-3 py-2 text-sm';
  const hasError = Boolean(message && !message.ok);
  const isSubmitError = message?.ok === false && message.kind === 'submit';

  return (
    <section
      aria-labelledby="account-settings-heading"
      className="rounded-2xl border border-slate-800 bg-slate-900/60 p-6"
    >
      <form onSubmit={submit} className="space-y-4">
        <h2 id="account-settings-heading" className="text-base font-semibold text-white">
          Account
        </h2>
      <p id={hintId} className="text-xs text-slate-400">
        Signed in as <span className="text-slate-200">{username}</span>. New passwords need at least 10 characters.
      </p>
      <div className="grid gap-4 sm:grid-cols-3">
        <FormField
          id="pw-current"
          label="Current password"
          invalid={isSubmitError}
          describedBy={isSubmitError ? errorId : undefined}
        >
          {(controlProps) => (
            <input
              {...controlProps}
              type="password"
              autoComplete="current-password"
              required
              value={current}
              onChange={(e) => setCurrent(e.target.value)}
              className={field}
            />
          )}
        </FormField>
        <FormField
          id="pw-new"
          label="New password"
          invalid={hasError}
          describedBy={hasError ? `${hintId} ${errorId}` : hintId}
        >
          {(controlProps) => (
            <input
              {...controlProps}
              type="password"
              autoComplete="new-password"
              required
              value={next}
              onChange={(e) => setNext(e.target.value)}
              className={field}
            />
          )}
        </FormField>
        <FormField
          id="pw-repeat"
          label="Repeat new password"
          invalid={hasError}
          describedBy={hasError ? errorId : undefined}
        >
          {(controlProps) => (
            <input
              {...controlProps}
              type="password"
              autoComplete="new-password"
              required
              value={repeat}
              onChange={(e) => setRepeat(e.target.value)}
              className={field}
            />
          )}
        </FormField>
      </div>
      <div className="flex items-center justify-between">
        {message ? (
          // Announced once through the live announcer (#7), so no role="alert"/"status" here.
          message.ok ? (
            <span className="text-xs text-emerald-400">{message.text}</span>
          ) : (
            <span id={errorId} className="text-xs text-rose-300">
              {message.text}
            </span>
          )
        ) : (
          <span />
        )}
        <button
          type="submit"
          disabled={busy}
          className="ui-btn-outline rounded-lg px-5 py-2 text-sm font-semibold disabled:opacity-50"
        >
          Change password
        </button>
      </div>
      </form>
    </section>
  );
}
