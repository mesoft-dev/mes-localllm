import { useState } from 'react';
import { ShieldCheck } from 'lucide-react';
import { api } from '../api';
import { Icon } from './Icon';

interface Props {
  /** True until the first account exists: the person creates it instead of signing in. */
  setupRequired: boolean;
  onSignedIn: (username: string) => void;
}

export function LoginScreen({ setupRequired, onSignedIn }: Props) {
  const [username, setUsername] = useState('');
  const [password, setPassword] = useState('');
  const [confirm, setConfirm] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const submit = async (e: React.FormEvent) => {
    e.preventDefault();
    setError(null);
    if (setupRequired && password !== confirm) {
      setError('The two passwords are not the same.');
      return;
    }
    setBusy(true);
    try {
      const status = setupRequired ? await api.setupAccount(username, password) : await api.login(username, password);
      onSignedIn(status.username ?? username);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Sign-in failed.');
    } finally {
      setBusy(false);
    }
  };

  const field = 'mt-1.5 w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-white';

  return (
    <div className="flex min-h-screen items-center justify-center bg-slate-950 px-4 text-slate-100">
      <form onSubmit={submit} className="w-full max-w-sm space-y-4 rounded-2xl border border-slate-800 bg-slate-900/60 p-6">
        <div className="flex items-center gap-3">
          <div className="flex h-10 w-10 items-center justify-center rounded-xl bg-emerald-500/15 text-emerald-400 ring-1 ring-emerald-500/30">
            <Icon icon={ShieldCheck} className="h-6 w-6" />
          </div>
          <div>
            <h1 className="text-lg font-bold text-white">MesGuard Local LLM</h1>
            <p className="text-xs text-slate-400">{setupRequired ? 'Create the first account' : 'Sign in to continue'}</p>
          </div>
        </div>

        {setupRequired && (
          <p className="text-xs text-slate-400">
            No account exists yet. The first one you create here becomes the account for this installation. Use at least 10
            characters for the password.
          </p>
        )}

        {error && (
          <p role="alert" className="rounded-lg border border-rose-500/40 bg-rose-500/10 px-3 py-2 text-sm text-rose-200">
            {error}
          </p>
        )}

        <div>
          <label htmlFor="login-user" className="block text-xs font-medium text-slate-300">
            User name
          </label>
          <input
            id="login-user"
            autoComplete="username"
            autoFocus
            required
            value={username}
            onChange={(e) => setUsername(e.target.value)}
            className={field}
          />
        </div>
        <div>
          <label htmlFor="login-password" className="block text-xs font-medium text-slate-300">
            Password
          </label>
          <input
            id="login-password"
            type="password"
            autoComplete={setupRequired ? 'new-password' : 'current-password'}
            required
            value={password}
            onChange={(e) => setPassword(e.target.value)}
            className={field}
          />
        </div>
        {setupRequired && (
          <div>
            <label htmlFor="login-confirm" className="block text-xs font-medium text-slate-300">
              Repeat the password
            </label>
            <input
              id="login-confirm"
              type="password"
              autoComplete="new-password"
              required
              value={confirm}
              onChange={(e) => setConfirm(e.target.value)}
              className={field}
            />
          </div>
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
