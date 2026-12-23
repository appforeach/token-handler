import React, { useState } from 'react';
import './App.css';

const bffUrl = process.env.REACT_APP_BFF_URL ?? '';

function App() {
  const [sessionId, setSessionId] = useState<string | null>(null);
  const [loginStatus, setLoginStatus] = useState<string>('');
  const [weather, setWeather] = useState<any>(null);
  const [internalData, setInternalApData] = useState<any>(null);
  const [userInfo, setUserInfo] = useState<string>('');
  const [userInfoLoading, setUserInfoLoading] = useState(false);

  
  const handleLogin = async () => {
    setLoginStatus('');

    window.location.href = `${bffUrl}/TokenHandler/login`;
  };

  // Logout is POST-only. A real form post (not fetch) lets the browser follow the BFF's redirects through
  // Keycloak's end-session endpoint and back to this app.
  const handleLogout = () => {
    setWeather(null);
    setInternalApData(null);
    setUserInfo('');

    const form = document.createElement('form');
    form.method = 'post';
    form.action = `${bffUrl}/TokenHandler/logout`;
    document.body.appendChild(form);
    form.submit();
  };

  const handleUserInfo = async () => {
    setUserInfo('');
    setUserInfoLoading(true);

    try {
      const response = await fetch(`${bffUrl}/TokenHandler/userinfo`, {
        credentials: 'include',
      });

      if (response.status === 401) {
        setUserInfo('No active session. Please log in first.');
      } else if (!response.ok) {
        setUserInfo(`User info request failed (${response.status}).`);
      } else {
        setUserInfo(JSON.stringify(await response.json(), null, 2));
      }
    } catch {
      setUserInfo('Could not load user info.');
    } finally {
      setUserInfoLoading(false);
    }
  };

    const handleWeather = async () => {
      // Check if sessionId exists in state and cookies
      const getCookie = (name: string) => {
        const match = document.cookie.match(new RegExp('(^| )' + name + '=([^;]+)'));
        return match ? match[2] : null;
      };
      // Ensure fetch sends cookies (including HttpOnly session-id) by setting credentials: 'include'
      // const cookieSessionId = getCookie('session-id');

      // debugger;

      // if (!sessionId && !cookieSessionId) {
      //   setWeather('No session. Please login first.');
      //   return;
      // }
      // const token = sessionId || cookieSessionId;
      // console.log('Using token:', token);


    // Call weather API with Bearer token
    const weatherResp = await fetch(`${bffUrl}/weatherforecast`, {
      // headers: { Authorization: `Bearer ${token}` },
      credentials: 'include', // This ensures browser cookies are sent
    });
    if (!weatherResp.ok) {
      setWeather('Weather API call failed.');
      return;
    }
    const weatherData = await weatherResp.json();
    setWeather(weatherData);
  };

      const handleInternalApi = async () => {
      // Check if sessionId exists in state and cookies
      const getCookie = (name: string) => {
        const match = document.cookie.match(new RegExp('(^| )' + name + '=([^;]+)'));
        return match ? match[2] : null;
      };


    // Call weather API with Bearer token
    const internalDataResp = await fetch(`${bffUrl}/InternalDataProxy`, {
      // headers: { Authorization: `Bearer ${token}` },
      credentials: 'include', // This ensures browser cookies are sent
    });
    if (!internalDataResp.ok) {
      setInternalApData('InternalDataProxy API call failed.');
      return;
    }
    const internalData = await internalDataResp.json();
    setInternalApData(internalData);
  };

  return (
    <div style={{ padding: 40 }}>
      <h2>POC Simple Frontend</h2>
      <button id="login-button" onClick={handleLogin}>Login</button>
      <button id="logout-button" onClick={handleLogout} style={{ marginLeft: 10 }}>Logout</button>
      <span style={{ marginLeft: 10 }}>{loginStatus}</span>
      <br /><br />
      <button id="userinfo-button" onClick={handleUserInfo} disabled={userInfoLoading}>
        {userInfoLoading ? 'Loading user info…' : 'Get User Info'}
      </button>
      <div id="userinfo-result" style={{ marginTop: 20 }} aria-live="polite">
        {userInfo && <pre>{userInfo}</pre>}
      </div>
      <button id="bff-api-button" onClick={handleWeather}>BFF &#8594; API</button>
      <div id="bff-api-result" style={{ marginTop: 20 }}>
        {weather && (
          <pre>{typeof weather === 'string' ? weather : JSON.stringify(weather, null, 2)}</pre>
        )}
      </div>

      <button id="internal-api-button" onClick={handleInternalApi}>BFF &#8594; API &#8594; Internal API</button>
      <div id="internal-api-result" style={{ marginTop: 20 }}>
        {internalData && (
          <pre>{typeof internalData === 'string' ? internalData : JSON.stringify(internalData, null, 2)}</pre>
        )}
      </div>
    </div>
  );
}

export default App;
