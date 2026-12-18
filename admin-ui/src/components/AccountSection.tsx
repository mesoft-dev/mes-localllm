import { useState } from 'react';
import { ApiError, api } from '../api';
import { useLiveAnnouncer } from './LiveAnnouncer';

interface Props {
  username: string;
  /** Called on a 401: the session has ended, so the person signs in again. */
  onSessionEnded: () => void;
}

export function AccountSection({ username, onSessionEnded }: Props) {
  const { announce } = useLiveAnnouncer();
  const [current, setCurrent] = useState('');
  const [next, setNext] = useState('');
  const [repeat, setRepeat] = useState('');
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);
  const [busy, setBusy] = useState(false);

  const showMessage = (ok: boolean, text: string) => {
    setMessage({ ok, text });
    announce(text, ok ? 'polite' : 'assertive');
  };

  const submit = async (e: React.FormEvent) => {
    e.preventDefault();
    setMessage(null);
    if (next !== repeat) {
      showMessage(false, 'The two new passwords are not the same.');
      return;
    }
    setBusy(true);
    try {
      await api.changePassword(current, next);
      setCurrent('');
      setNext('');
      setRepeat('');
      showMessage(true, 'Password changed. Any other signed-in browsers were signed out.');
    } catch (err) {
      if (err instanceof ApiError && err.status === 401) {
        onSessionEnded();
        return;
      }
      showMessage(false, err instanceof Error ? err.message : 'Could not change the password.');
    } finally {
      setBusy(false);
    }
  };

  const field = 'mt-1.5 w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-white';

  return (
    <section
      aria-labelledby="account-settings-heading"
      className="rounded-2xl border border-slate-800 bg-slate-900/60 p-6"
    >
      <form onSubmit={submit} className="space-y-4">
        <h2 id="account-settings-heading" className="text-base font-semibold text-white">
          Account
        </h2>
      <p className="text-xs text-slate-400">
        Signed in as <span className="text-slate-200">{username}</span>. New passwords need at least 10 characters.
      </p>
      <div className="grid gap-4 sm:grid-cols-3">
        <div>
          <label htmlFor="pw-current" className="block text-xs font-medium text-slate-300">
            Current password
          </label>
          <input id="pw-current" type="password" autoComplete="current-password" required value={current} onChange={(e) => setCurrent(e.target.value)} className={field} />
        </div>
        <div>
          <label htmlFor="pw-new" className="block text-xs font-medium text-slate-300">
            New password
          </label>
          <input id="pw-new" type="password" autoComplete="new-password" required value={next} onChange={(e) => setNext(e.target.value)} className={field} />
        </div>
        <div>
          <label htmlFor="pw-repeat" className="block text-xs font-medium text-slate-300">
            Repeat new password
          </label>
          <input id="pw-repeat" type="password" autoComplete="new-password" required value={repeat} onChange={(e) => setRepeat(e.target.value)} className={field} />
        </div>
      </div>
      <div className="flex items-center justify-between">
        {message ? (
          <span className={`text-xs ${message.ok ? 'text-emerald-400' : 'text-rose-300'}`}>
            {message.text}
          </span>
        ) : (
          <span />
        )}
        <button
          type="submit"
          disabled={busy}
          className="rounded-lg border border-slate-700 bg-slate-800 px-5 py-2 text-sm font-semibold text-slate-100 hover:bg-slate-700 disabled:opacity-50"
        >
          Change password
        </button>
      </div>
      </form>
    </section>
  );
}
