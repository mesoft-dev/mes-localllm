import { useId, useState } from 'react';
import { ShieldCheck } from 'lucide-react';
import { api } from '../api';
import { FormField } from './FormField';

interface Props {
  /** True until the first account exists: the person creates it instead of signing in. */
  setupRequired: boolean;
  onSignedIn: (username: string) => void;
}

export function LoginScreen({ setupRequired, onSignedIn }: Props) {
  const formErrorId = useId();
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const [confirm, setConfirm] = useState('');
  const [error, setError] = useState<{ kind: 'mismatch' | 'submit'; text: string } | null>(null);
  const [busy, setBusy] = useState(false);

  const submit = async (e: React.FormEvent) => {
    e.preventDefault();
    setError(null);
    if (setupRequired && password !== confirm) {
      setError({ kind: 'mismatch', text: 'The two passwords are not the same.' });
      return;
    }
    setBusy(true);
    try {
      const status = setupRequired ? await api.setupAccount(username, password) : await api.login(username, password);
      onSignedIn(status.username ?? username);
    } catch (err) {
      setError({ kind: 'submit', text: err instanceof Error ? err.message : 'Sign-in failed.' });
    } finally {
      setBusy(false);
    }
  };

  const field = 'mt-1.5 w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-white';
  const isMismatch = error?.kind === 'mismatch';
  const isSubmitError = error?.kind === 'submit';

  return (
    <div className="flex min-h-screen items-center justify-center bg-slate-950 px-4 text-slate-100">
      <form onSubmit={submit} className="w-full max-w-sm space-y-4 rounded-2xl border border-slate-800 bg-slate-900/60 p-6">
        <div className="flex items-center gap-3">
          <div className="flex h-10 w-10 items-center justify-center rounded-xl bg-emerald-500/15 text-emerald-400 ring-1 ring-emerald-500/30">
            <ShieldCheck className="h-6 w-6" />
          </div>
          <div>
            <h1 className="text-lg font-bold text-white">MesGuard Local LLM</h1>
            <p className="text-xs text-slate-400">{setupRequired ? 'Create the first account' : 'Sign in to continue'}</p>
          </div>
        </div>

        {setupRequired && (
          <p className="text-xs text-slate-400">
            No account exists yet. The first one you create here becomes the account for this installation.
          </p>
        )}

        {error && (
          <p
            id={formErrorId}
            role="alert"
            className="rounded-lg border border-rose-500/40 bg-rose-500/10 px-3 py-2 text-sm text-rose-200"
          >
            {error.text}
          </p>
        )}

        <FormField
          id="login-user"
          label="User name"
          invalid={isSubmitError}
          describedBy={isSubmitError ? formErrorId : undefined}
        >
          {(controlProps) => (
            <input
              {...controlProps}
              autoComplete="username"
              autoFocus
              required
              value={username}
              onChange={(e) => setUsername(e.target.value)}
              className={field}
            />
          )}
        </FormField>

        <FormField
          id="login-password"
          label="Password"
          hint={setupRequired ? 'Use at least 10 characters for the password.' : undefined}
          invalid={Boolean(error)}
          describedBy={error ? formErrorId : undefined}
        >
          {(controlProps) => (
            <input
              {...controlProps}
              type="password"
              autoComplete={setupRequired ? 'new-password' : 'current-password'}
              required
              value={password}
              onChange={(e) => setPassword(e.target.value)}
              className={field}
            />
          )}
        </FormField>

        {setupRequired && (
          <FormField
            id="login-confirm"
            label="Repeat the password"
            invalid={isMismatch}
            describedBy={isMismatch ? formErrorId : undefined}
          >
            {(controlProps) => (
              <input
                {...controlProps}
                type="password"
                autoComplete="new-password"
                required
                value={confirm}
                onChange={(e) => setConfirm(e.target.value)}
                className={field}
              />
            )}
          </FormField>
        )}

        <button
          type="submit"
          disabled={busy}
          className="w-full rounded-lg bg-emerald-600 px-5 py-2 text-sm font-semibold text-white hover:bg-emerald-500 disabled:opacity-50"
        >
          {busy ? 'Please wait…' : setupRequired ? 'Create account' : 'Sign in'}
        </button>
      </form>
    </div>
  );
}
