using System.Collections.Generic;
using UnityEngine;

public class GameObjectTogglerListUI : MonoBehaviour
{
    public class GameobjectTogglerDesc
    {
        public GameObject gameObject;
        public bool startActive;
    }



    [SerializeField] public List<GameobjectTogglerDesc> _targets = new List<GameobjectTogglerDesc>();
    [SerializeField] private GameObjectTogglerUI _togglerPrefab;
    [SerializeField] private Transform _container;
    private bool firstTime = true;


    public void Add(GameObject gameObject, bool startActive)
    {
        gameObject.SetActive(startActive);
        _targets.Add(new GameobjectTogglerDesc() { gameObject = gameObject, startActive = startActive });
    }

    private void OnEnable()
    {
        if (!firstTime)
            return;

        firstTime = false;

        foreach (var target in _targets)
        {
            var toggler = Instantiate(_togglerPrefab, _container);
            toggler.Initialize(target.gameObject);
        }
    }
}
