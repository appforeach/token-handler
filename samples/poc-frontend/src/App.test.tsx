import React from 'react';
import { fireEvent, render, screen } from '@testing-library/react';
import App from './App';

const originalFetch = global.fetch;

afterEach(() => {
  global.fetch = originalFetch;
});

test('loads and displays user info with session cookies', async () => {
  const profile = { sub: 'user-123', preferred_username: 'alice', roles: ['user'] };
  global.fetch = jest.fn().mockResolvedValue({
    ok: true,
    json: async () => profile,
  });

  render(<App />);
  fireEvent.click(screen.getByRole('button', { name: 'Get User Info' }));

  expect(global.fetch).toHaveBeenCalledWith(
    `${process.env.REACT_APP_BFF_URL ?? ''}/TokenHandler/userinfo`,
    { credentials: 'include' }
  );
  expect(await screen.findByText(/"preferred_username": "alice"/)).toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Get User Info' })).toBeEnabled();
});

test('prompts the user to log in when user info returns 401', async () => {
  global.fetch = jest.fn().mockResolvedValue({ ok: false, status: 401 });

  render(<App />);
  fireEvent.click(screen.getByRole('button', { name: 'Get User Info' }));

  expect(await screen.findByText('No active session. Please log in first.')).toBeInTheDocument();
});

test('displays a message when the user info request fails', async () => {
  global.fetch = jest.fn().mockRejectedValue(new Error('Network error'));

  render(<App />);
  fireEvent.click(screen.getByRole('button', { name: 'Get User Info' }));

  expect(await screen.findByText('Could not load user info.')).toBeInTheDocument();
});
